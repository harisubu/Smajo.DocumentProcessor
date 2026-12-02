using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>
/// The processing queue on <c>processing_jobs</c>. One atomic <c>UPDATE … WHERE id = (SELECT … FOR UPDATE SKIP LOCKED)</c>
/// claims a job, so several workers can poll concurrently without ever processing the same document twice. A job
/// whose lease expired (crashed worker) is claimable again.
/// </summary>
internal sealed class EfProcessingJobQueue : IProcessingJobQueue
{
    private readonly POProcessorDbContext _context;

    public EfProcessingJobQueue(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task<ClaimedProcessingJob?> TryClaimNextAsync(string workerId, DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken)
    {
        var lockedUntil = now + lease;
        var claimed = (await _context.Database.SqlQuery<ClaimRow>($"""
            UPDATE po_processor.processing_jobs AS job
            SET status = 'Running', locked_by = {workerId}, locked_until = {lockedUntil}, attempt_count = job.attempt_count + 1
            WHERE job.id = (
                SELECT candidate.id FROM po_processor.processing_jobs AS candidate
                WHERE (candidate.status = 'Pending' AND candidate.available_at <= {now})
                   OR (candidate.status = 'Running' AND candidate.locked_until < {now})
                ORDER BY candidate.available_at, candidate.id
                LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING job.id AS "JobId", job.document_id AS "DocumentId", job.attempt_count AS "AttemptCount"
            """).ToListAsync(cancellationToken)).SingleOrDefault();

        if (claimed is null)
        {
            return null;
        }

        await _context.Documents
            .Where(document => document.Id == claimed.DocumentId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(document => document.ProcessingStatus, DocumentProcessingStatus.Processing), cancellationToken);

        var source = await (from document in _context.Documents.AsNoTracking()
                            join file in _context.DocumentFiles.AsNoTracking() on document.Id equals file.DocumentId
                            where document.Id == claimed.DocumentId && file.Kind == DocumentFileKind.OriginalPdf
                            select new { document.OriginalFileName, File = file }).SingleAsync(cancellationToken);

        return new ClaimedProcessingJob(
            claimed.JobId,
            claimed.DocumentId,
            claimed.AttemptCount,
            lockedUntil,
            source.OriginalFileName,
            new StoredDocumentFile(
                source.File.Id, source.File.Kind, source.File.StorageKey, source.File.Sha256, source.File.SizeBytes,
                source.File.ContentType, source.File.PageCount, source.File.CreatedAt));
    }

    /// <summary>Result row of the claim statement (columns aliased to these property names).</summary>
    internal sealed class ClaimRow
    {
        public long JobId { get; set; }

        public Guid DocumentId { get; set; }

        public int AttemptCount { get; set; }
    }
}
