using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents.Serialization;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Documents.Processing;

/// <summary>
/// Processes one queued document: reads the stored original PDF, runs the existing text/OCR extraction and the
/// purchase-order extraction unchanged (now with the real document id in every evidence record), stores the text
/// extraction as an immutable artifact and persists the extraction result, the current PO values, the customer match,
/// the initial review status, the status transitions, the audit and the job completion in one transaction.
/// </summary>
/// <remarks>
/// Failures: an invalid or unprocessable document (validation and PDF errors) fails permanently; environment problems
/// (OCR engine or language data unavailable, database or storage errors) are retried with back-off up to
/// <see cref="ProcessingQueueOptions.MaxAttempts"/>. Logs contain ids, counts and error codes only.
/// </remarks>
public sealed partial class DocumentProcessingService
{
    private static readonly string ApplicationVersion =
        typeof(DocumentProcessingService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    private readonly IProcessingJobQueue _queue;
    private readonly IDocumentStore _documents;
    private readonly IDocumentFileStore _files;
    private readonly IDocumentTextExtractionService _textExtraction;
    private readonly IPurchaseOrderExtractor _purchaseOrderExtractor;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly ProcessingQueueOptions _options;
    private readonly Rules.RuleEngine _ruleEngine;
    private readonly ILogger<DocumentProcessingService> _logger;

    public DocumentProcessingService(
        IProcessingJobQueue queue,
        IDocumentStore documents,
        IDocumentFileStore files,
        IDocumentTextExtractionService textExtraction,
        IPurchaseOrderExtractor purchaseOrderExtractor,
        IAuditWriter audit,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        IOptions<ProcessingQueueOptions> options,
        Rules.RuleEngine ruleEngine,
        ILogger<DocumentProcessingService> logger)
    {
        _queue = queue;
        _documents = documents;
        _files = files;
        _textExtraction = textExtraction;
        _purchaseOrderExtractor = purchaseOrderExtractor;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _options = options.Value;
        _ruleEngine = ruleEngine;
        _logger = logger;
    }

    /// <summary>Claims and processes the next due job. Returns false when the queue is empty.</summary>
    public async Task<bool> ProcessNextAsync(string workerId, CancellationToken cancellationToken)
    {
        var job = await _queue.TryClaimNextAsync(workerId, Now, TimeSpan.FromMinutes(_options.LeaseMinutes), cancellationToken);
        if (job is null)
        {
            return false;
        }

        using var scope = _logger.BeginScope(new Dictionary<string, object> { ["DocumentId"] = job.DocumentId, ["JobId"] = job.JobId });
        if (job.AttemptCount > _options.MaxAttempts)
        {
            // Claimed again after a crash although the attempts are used up.
            await FailAsync(job, "ProcessingAttemptsExhausted", cancellationToken);
            return true;
        }

        LogProcessingStarted(job.AttemptCount);
        try
        {
            await ProcessAsync(job, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown: the lease expires and the job is claimed again later.
            throw;
        }
        catch (Exception exception) when (IsPermanent(exception))
        {
            await FailAsync(job, ErrorCode(exception), cancellationToken);
        }
        catch (Exception exception)
        {
            await RetryOrFailAsync(job, ErrorCode(exception), exception.GetType().Name, cancellationToken);
        }

        return true;
    }

    private async Task ProcessAsync(ClaimedProcessingJob job, CancellationToken cancellationToken)
    {
        DocumentTextExtractionResult text;
        await using (var pdf = await _files.OpenReadAsync(job.OriginalPdf.StorageKey, cancellationToken))
        {
            text = await _textExtraction.ExtractTextAsync(
                new DocumentUpload(job.OriginalFileName, job.OriginalPdf.ContentType, job.OriginalPdf.SizeBytes, pdf), cancellationToken);
        }

        var context = PurchaseOrderExtractionContext.FromExtraction(text, new DocumentId(job.DocumentId), _timeProvider);
        var result = await _purchaseOrderExtractor.ExtractAsync(context, cancellationToken);
        var dto = PurchaseOrderExtractionJson.ToDto(result);
        var json = JsonSerializer.Serialize(dto, PurchaseOrderExtractionJson.Options);

        // Immutable text-extraction artifact: the words that evidence references resolve against.
        var now = Now;
        var textKey = DocumentStorageConventions.TextExtractionKey(job.OriginalPdf.StorageKey, result.Id.Value);
        using var counter = new CountingStream();
        await _files.WriteNewAsync(
            textKey,
            async (target, ct) =>
            {
                counter.Inner = target;
                await DocumentStorageConventions.WriteTextExtractionAsync(counter, text.ToResponse(), ct);
            },
            cancellationToken);

        try
        {
            var mappings = await _documents.GetCustomerMappingsAsync(cancellationToken);
            var (matchStatus, customerId) = CustomerMatcher.Match(result.PurchaseOrder, mappings);
            var confidences = (dto.FieldStates ?? []).Select(state => state.OcrConfidence).OfType<double>().ToList();
            var reviewStatus = InitialReviewStatus(result.Status);
            var textFile = new StoredDocumentFile(
                Guid.CreateVersion7(), DocumentFileKind.TextExtraction, textKey, counter.Sha256(), counter.Length,
                DocumentStorageConventions.TextExtractionContentType, text.Document.PageCount, now);

            var processed = new ProcessedDocument(
                job.JobId,
                job.DocumentId,
                result.Id.Value,
                result.Status,
                json,
                dto,
                result.Validation?.Outcome,
                result.Warnings.Count,
                EngineInfo(text),
                textFile,
                reviewStatus,
                matchStatus,
                customerId,
                confidences.Count > 0 ? confidences.Min() : null,
                confidences.Count > 0 ? confidences.Average() : null,
                now);

            var sequence = await _documents.NextExtractionSequenceAsync(job.DocumentId, cancellationToken);
            await _documents.StageProcessedAsync(processed, sequence, cancellationToken);
            _audit.Add(new AuditEntry(
                "Document.Processed", "Document", job.DocumentId.ToString(), AuditActor.System, now, null,
                new
                {
                    ExtractionId = result.Id.Value,
                    Sequence = sequence,
                    ExtractionStatus = result.Status.ToString(),
                    ReviewStatus = reviewStatus.ToString(),
                    CustomerMatch = matchStatus.ToString(),
                    CustomerId = customerId,
                    text.Document.PageCount,
                    Warnings = result.Warnings.Count,
                },
                job.DocumentId));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            LogProcessed(text.Document.PageCount, result.Status.ToString(), reviewStatus.ToString(), matchStatus.ToString());
        }
        catch
        {
            await _files.DeleteUncommittedAsync(textKey, CancellationToken.None);
            throw;
        }

        // Phase 1G-2: customer rules run once, after the processing commit. Their failure never fails processing; the
        // document then stays in manual review.
        try
        {
            await _ruleEngine.EvaluateAfterProcessingAsync(job.DocumentId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogRulesFailed(exception.GetType().Name);
        }
    }

    /// <summary>A complete extraction is ready for review; anything incomplete, ambiguous or failed needs correction first.</summary>
    internal static DocumentReviewStatus InitialReviewStatus(PurchaseOrderExtractionStatus status) =>
        status == PurchaseOrderExtractionStatus.Completed ? DocumentReviewStatus.PendingReview : DocumentReviewStatus.NeedsCorrection;

    private async Task FailAsync(ClaimedProcessingJob job, string errorCode, CancellationToken cancellationToken)
    {
        var now = Now;
        await _documents.StageFailedAsync(job.JobId, job.DocumentId, errorCode, now, cancellationToken);
        _audit.Add(new AuditEntry(
            "Document.ProcessingFailed", "Document", job.DocumentId.ToString(), AuditActor.System, now, null,
            new { ErrorCode = errorCode, job.AttemptCount }, job.DocumentId));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogProcessingFailed(errorCode, job.AttemptCount);
    }

    private async Task RetryOrFailAsync(ClaimedProcessingJob job, string errorCode, string exceptionType, CancellationToken cancellationToken)
    {
        if (job.AttemptCount >= _options.MaxAttempts)
        {
            await FailAsync(job, errorCode, cancellationToken);
            return;
        }

        var retryAt = Now.AddSeconds(_options.RetryDelaySeconds * Math.Pow(2, job.AttemptCount - 1));
        await _documents.StageRetryAsync(job.JobId, job.DocumentId, errorCode, retryAt, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogProcessingRetry(errorCode, exceptionType, job.AttemptCount);
    }

    /// <summary>The document itself cannot be processed; retrying would give the same result.</summary>
    private static bool IsPermanent(Exception exception) =>
        exception is DocumentValidationException or PdfExtractionException { Error: not PdfExtractionError.FileNotFound };

    private static string ErrorCode(Exception exception) => exception switch
    {
        DocumentValidationException validation => validation.Error.ToString(),
        PdfExtractionException extraction => extraction.Error.ToString(),
        OcrProcessingException ocr => ocr.Error.ToString(),
        FileNotFoundException => "OriginalFileMissing",
        _ => "ProcessingError",
    };

    private static string EngineInfo(DocumentTextExtractionResult text) => JsonSerializer.Serialize(
        new
        {
            ApplicationVersion,
            text.Document.PageCount,
            DocumentContentType = text.Classification.ContentType.ToString(),
            ExtractionMethods = text.Document.ExtractionMethods.Select(method => method.ToString()).ToArray(),
            OcrPagesCompleted = text.Document.Pages.Count(page => page.Ocr.Status == PageOcrStatus.Completed),
            OcrPagesFailed = text.Document.Pages.Count(page => page.Ocr.Status == PageOcrStatus.Failed),
            OcrLanguages = text.Document.Pages.Select(page => page.Ocr.Languages).OfType<string>().Distinct().ToArray(),
        },
        DocumentStorageConventions.TextExtractionJsonOptions);

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    [LoggerMessage(Level = LogLevel.Information, Message = "Document processing started (attempt {Attempt})")]
    private partial void LogProcessingStarted(int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Document processed. Pages: {PageCount}, extraction: {ExtractionStatus}, review: {ReviewStatus}, customer: {CustomerMatch}")]
    private partial void LogProcessed(int pageCount, string extractionStatus, string reviewStatus, string customerMatch);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Customer rules could not be evaluated ({ExceptionType}); the document stays in manual review")]
    private partial void LogRulesFailed(string exceptionType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Document processing failed permanently ({ErrorCode}, attempt {Attempt})")]
    private partial void LogProcessingFailed(string errorCode, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Document processing will be retried ({ErrorCode}, {ExceptionType}, attempt {Attempt})")]
    private partial void LogProcessingRetry(string errorCode, string exceptionType, int attempt);

    /// <summary>Counts and hashes the bytes written to the file store (the compressed artifact).</summary>
    private sealed class CountingStream : Stream
    {
        private readonly System.Security.Cryptography.IncrementalHash _hash =
            System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);

        public Stream Inner { get; set; } = Null;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => _length;

        public override long Position { get => _length; set => throw new NotSupportedException(); }

        private long _length;

        public string Sha256() => Convert.ToHexStringLower(_hash.GetHashAndReset());

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _hash.AppendData(buffer);
            _length += buffer.Length;
            Inner.Write(buffer);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _hash.AppendData(buffer.Span);
            _length += buffer.Length;
            await Inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => Inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => Inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
