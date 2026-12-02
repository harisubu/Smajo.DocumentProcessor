using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.Integration;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>
/// EF Core implementation of <see cref="IIntegrationStore"/>. Claims use one atomic
/// <c>UPDATE … WHERE id = (SELECT … FOR UPDATE SKIP LOCKED)</c>, as the processing queue does, so several workers never
/// send the same job concurrently; a job whose lease expired (crashed worker) is claimable again.
/// </summary>
internal sealed class EfIntegrationStore : IIntegrationStore
{
    private readonly POProcessorDbContext _context;

    public EfIntegrationStore(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task<ClaimedIntegrationJob?> TryClaimNextAsync(string workerId, DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken)
    {
        var lockedUntil = now + lease;
        var claimed = (await _context.Database.SqlQuery<ClaimRow>($"""
            UPDATE po_processor.integration_jobs AS job
            SET status = 'Running', locked_by = {workerId}, locked_until = {lockedUntil}, attempt_count = job.attempt_count + 1
            WHERE job.id = (
                SELECT candidate.id FROM po_processor.integration_jobs AS candidate
                WHERE (candidate.status = 'Pending' AND candidate.available_at <= {now})
                   OR (candidate.status = 'Running' AND candidate.locked_until < {now})
                ORDER BY candidate.available_at, candidate.id
                LIMIT 1
                FOR UPDATE SKIP LOCKED)
            RETURNING job.id AS "JobId", job.document_id AS "DocumentId", job.snapshot_id AS "SnapshotId",
                job.idempotency_key AS "IdempotencyKey", job.target_kind AS "TargetKind", job.attempt_count AS "AttemptCount"
            """).ToListAsync(cancellationToken)).SingleOrDefault();
        if (claimed is null)
        {
            return null;
        }

        await _context.Documents
            .Where(document => document.Id == claimed.DocumentId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(document => document.IntegrationStatus, DocumentIntegrationStatus.IntegrationInProgress), cancellationToken);
        return new ClaimedIntegrationJob(claimed.JobId, claimed.DocumentId, claimed.SnapshotId, claimed.IdempotencyKey, claimed.TargetKind, claimed.AttemptCount, now);
    }

    public async Task<IntegrationJobSource> GetSourceAsync(ClaimedIntegrationJob job, CancellationToken cancellationToken)
    {
        var snapshot = await _context.ApprovedSnapshots.AsNoTracking().SingleAsync(item => item.Id == job.SnapshotId, cancellationToken);

        // The customer's current master data: an Epicor reference maintained after approval is used on retry.
        var customer = snapshot.CustomerId is { } customerId
            ? await _context.Customers.AsNoTracking()
                .Where(item => item.Id == customerId)
                .Select(item => new IntegrationCustomer(item.Id, item.Code, item.Name, item.EpicorCompany, item.EpicorCustId, item.EpicorCustNum))
                .SingleOrDefaultAsync(cancellationToken)
            : null;
        return new IntegrationJobSource(snapshot.PurchaseOrder, snapshot.CustomerPoNumber, customer);
    }

    public async Task StageResultAsync(IntegrationAttemptResult result, CancellationToken cancellationToken)
    {
        var job = await _context.IntegrationJobs.SingleAsync(item => item.Id == result.Job.JobId, cancellationToken);
        var document = await _context.Documents.SingleAsync(item => item.Id == result.Job.DocumentId, cancellationToken);
        _context.IntegrationAttempts.Add(new IntegrationAttemptEntity
        {
            JobId = job.Id,
            AttemptNumber = result.Job.AttemptCount,
            StartedAt = result.Job.StartedAt,
            FinishedAt = result.FinishedAt,
            Outcome = result.Outcome,
            ErrorCode = Truncate(result.ErrorCode, 100),
            ErrorMessage = Truncate(result.ErrorMessage, 1000),
            ExternalId = Truncate(result.Reference?.ExternalId, 200),
        });

        job.LockedBy = null;
        job.LockedUntil = null;
        switch (result.Outcome)
        {
            case IntegrationAttemptOutcome.Succeeded:
                job.Status = IntegrationJobStatus.Succeeded;
                job.ExternalId = Truncate(result.Reference!.ExternalId, 200);
                job.ExternalDisplayNumber = Truncate(result.Reference.DisplayNumber, 100);
                job.LastErrorCode = null;
                job.LastErrorMessage = null;
                job.CompletedAt = result.FinishedAt;
                Transition(document, DocumentIntegrationStatus.Integrated, WorkflowAction.IntegrationSucceeded, result.FinishedAt, ActorType.System, null);
                break;
            case IntegrationAttemptOutcome.PermanentFailure:
                job.Status = IntegrationJobStatus.Failed;
                job.LastErrorCode = Truncate(result.ErrorCode, 100);
                job.LastErrorMessage = Truncate(result.ErrorMessage, 1000);
                job.CompletedAt = result.FinishedAt;
                Transition(document, DocumentIntegrationStatus.IntegrationFailed, WorkflowAction.IntegrationFailed, result.FinishedAt, ActorType.System, null);
                break;
            default:
                job.Status = IntegrationJobStatus.Pending;
                job.AvailableAt = result.RetryAt ?? result.FinishedAt;
                job.LastErrorCode = Truncate(result.ErrorCode, 100);
                job.LastErrorMessage = Truncate(result.ErrorMessage, 1000);
                document.IntegrationStatus = DocumentIntegrationStatus.IntegrationPending; // retried automatically, no transition
                break;
        }
    }

    public async Task<PagedResult<IntegrationJobView>> ListAsync(IntegrationJobStatus? status, Guid? documentId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var jobs = _context.IntegrationJobs.AsNoTracking();
        if (status is { } value)
        {
            jobs = jobs.Where(job => job.Status == value);
        }

        if (documentId is { } id)
        {
            jobs = jobs.Where(job => job.DocumentId == id);
        }

        var total = await jobs.CountAsync(cancellationToken);
        var rows = await Rows(jobs).OrderByDescending(row => row.Job.CreatedAt).ThenByDescending(row => row.Job.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new PagedResult<IntegrationJobView>(rows.Select(row => View(row, [])).ToList(), page, pageSize, total);
    }

    public async Task<IntegrationJobView?> GetAsync(long jobId, CancellationToken cancellationToken)
    {
        var row = await Rows(_context.IntegrationJobs.AsNoTracking().Where(job => job.Id == jobId)).SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        var attempts = await _context.IntegrationAttempts.AsNoTracking()
            .Where(attempt => attempt.JobId == jobId)
            .OrderBy(attempt => attempt.Id)
            .Select(attempt => new IntegrationAttemptView(attempt.AttemptNumber, attempt.StartedAt, attempt.FinishedAt, attempt.Outcome, attempt.ErrorCode, attempt.ErrorMessage, attempt.ExternalId))
            .ToListAsync(cancellationToken);
        return View(row, attempts);
    }

    public async Task<bool> StageRetryAsync(long jobId, Guid userId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var job = await _context.IntegrationJobs.SingleOrDefaultAsync(item => item.Id == jobId, cancellationToken);
        if (job is not { Status: IntegrationJobStatus.Failed })
        {
            return false;
        }

        job.Status = IntegrationJobStatus.Pending;
        job.AttemptCount = 0; // a fresh set of attempts; the earlier ones stay in integration_attempts
        job.AvailableAt = now;
        job.CompletedAt = null;
        var document = await _context.Documents.SingleAsync(item => item.Id == job.DocumentId, cancellationToken);
        Transition(document, DocumentIntegrationStatus.IntegrationPending, WorkflowAction.IntegrationRetried, now, ActorType.User, userId);
        return true;
    }

    private void Transition(PurchaseOrderDocumentEntity document, DocumentIntegrationStatus to, WorkflowAction action, DateTimeOffset at, ActorType actor, Guid? userId)
    {
        _context.StatusTransitions.Add(new DocumentStatusTransitionEntity
        {
            DocumentId = document.Id,
            StatusKind = WorkflowStatusKind.Integration,
            FromStatus = document.IntegrationStatus.ToString(),
            ToStatus = to.ToString(),
            Action = action,
            ActorType = actor,
            ActorUserId = userId,
            OccurredAt = at,
        });
        document.IntegrationStatus = to;
    }

    private IQueryable<JobRow> Rows(IQueryable<IntegrationJobEntity> jobs) =>
        from job in jobs
        join document in _context.Documents.AsNoTracking() on job.DocumentId equals document.Id
        join snapshot in _context.ApprovedSnapshots.AsNoTracking() on job.SnapshotId equals snapshot.Id
        select new JobRow { Job = job, FileName = document.OriginalFileName, CustomerPoNumber = snapshot.CustomerPoNumber };

    private static IntegrationJobView View(JobRow row, IReadOnlyList<IntegrationAttemptView> attempts) => new(
        row.Job.Id, row.Job.DocumentId, row.FileName, row.CustomerPoNumber, row.Job.SnapshotId, row.Job.TargetKind, row.Job.Status,
        row.Job.AttemptCount, row.Job.AvailableAt, row.Job.LastErrorCode, row.Job.LastErrorMessage, row.Job.ExternalId,
        row.Job.ExternalDisplayNumber, row.Job.CreatedAt, row.Job.CompletedAt, attempts);

    private static string? Truncate(string? value, int length) => value is null || value.Length <= length ? value : value[..length];

    private sealed class JobRow
    {
        public required IntegrationJobEntity Job { get; init; }

        public required string FileName { get; init; }

        public required string CustomerPoNumber { get; init; }
    }

    /// <summary>Result row of the claim statement (columns aliased to these property names).</summary>
    internal sealed class ClaimRow
    {
        public long JobId { get; set; }

        public Guid DocumentId { get; set; }

        public Guid SnapshotId { get; set; }

        public string IdempotencyKey { get; set; } = string.Empty;

        public string TargetKind { get; set; } = string.Empty;

        public int AttemptCount { get; set; }
    }
}
