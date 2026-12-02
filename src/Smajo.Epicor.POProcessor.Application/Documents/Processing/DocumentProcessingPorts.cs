namespace Smajo.Epicor.POProcessor.Application.Documents.Processing;

/// <summary>
/// Document persistence for upload and processing. Methods named <c>Stage…</c>/<c>Add…</c> stage changes that
/// <see cref="Abstractions.IUnitOfWork"/> commits; the others read or act immediately.
/// </summary>
public interface IDocumentStore
{
    /// <summary>Stages the document (status Queued), its original-PDF file record and a pending processing job.</summary>
    void AddUploaded(NewDocument document);

    /// <summary>Documents (not archived) whose original PDF has the given SHA-256, oldest first.</summary>
    Task<IReadOnlyList<Guid>> FindByOriginalSha256Async(string sha256, CancellationToken cancellationToken);

    Task<DocumentProcessingState?> GetProcessingStateAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>The next extraction sequence number of a document (1 for the first run).</summary>
    Task<int> NextExtractionSequenceAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>Enabled identification mappings of active customers, by priority.</summary>
    Task<IReadOnlyList<CustomerMapping>> GetCustomerMappingsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stages a successful run: text-extraction file, immutable extraction result, current header and lines, the
    /// document's new statuses, the status transitions and the job's completion.
    /// </summary>
    Task StageProcessedAsync(ProcessedDocument processed, int extractionSequence, CancellationToken cancellationToken);

    /// <summary>Stages a permanent failure: the document becomes ProcessingFailed and the job Failed.</summary>
    Task StageFailedAsync(long jobId, Guid documentId, string errorCode, DateTimeOffset failedAt, CancellationToken cancellationToken);

    /// <summary>Stages a retry: the job becomes Pending again at <paramref name="retryAt"/>, the document Queued.</summary>
    Task StageRetryAsync(long jobId, Guid documentId, string errorCode, DateTimeOffset retryAt, CancellationToken cancellationToken);
}

/// <summary>The PostgreSQL job queue (claimed with <c>FOR UPDATE SKIP LOCKED</c>, so workers never share a job).</summary>
public interface IProcessingJobQueue
{
    /// <summary>
    /// Claims the oldest due job (pending and available, or running with an expired lease after a crash) and marks
    /// its document Processing. Commits immediately. Returns null when nothing is due.
    /// </summary>
    Task<ClaimedProcessingJob?> TryClaimNextAsync(string workerId, DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken);
}
