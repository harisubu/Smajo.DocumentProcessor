using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

/// <summary>
/// The aggregate root of one uploaded customer purchase order (table <c>purchase_order_documents</c>). Its id is the
/// <c>DocumentId</c> written into the extraction evidence. Every command on the document updates this row, so its
/// <see cref="Version"/> (xmin) detects concurrent changes.
/// </summary>
public sealed class PurchaseOrderDocumentEntity
{
    public Guid Id { get; set; }

    public Guid? CustomerId { get; set; }

    public CustomerMatchStatus CustomerMatchStatus { get; set; } = CustomerMatchStatus.Pending;

    /// <summary>The client-supplied file name (untrusted; display only, never used as a path).</summary>
    public string OriginalFileName { get; set; } = string.Empty;

    /// <summary>The uploading user; null for future non-interactive channels.</summary>
    public Guid? UploadedBy { get; set; }

    public DateTimeOffset UploadedAt { get; set; }

    public DocumentProcessingStatus ProcessingStatus { get; set; } = DocumentProcessingStatus.Uploaded;

    public string? ProcessingErrorCode { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>Null until processing has produced an extraction result.</summary>
    public DocumentReviewStatus? ReviewStatus { get; set; }

    public DocumentIntegrationStatus IntegrationStatus { get; set; } = DocumentIntegrationStatus.NotRequested;

    /// <summary>The extraction result the current values were initialised from.</summary>
    public Guid? CurrentExtractionId { get; set; }

    public bool IsCorrected { get; set; }

    public int CorrectionCount { get; set; }

    public DateTimeOffset? ApprovedAt { get; set; }

    public Guid? ApprovedBy { get; set; }

    public DateTimeOffset? RejectedAt { get; set; }

    public Guid? RejectedBy { get; set; }

    /// <summary>Last change of any status; drives "pending by age" and sorting.</summary>
    public DateTimeOffset StatusChangedAt { get; set; }

    /// <summary>Lowest OCR confidence of the resolved fields (0..1); null for digital text.</summary>
    public double? MinOcrConfidence { get; set; }

    /// <summary>Mean OCR confidence of the resolved fields (0..1); null for digital text.</summary>
    public double? MeanOcrConfidence { get; set; }

    /// <summary>Documents are archived, never deleted, so their history stays intact.</summary>
    public DateTimeOffset? ArchivedAt { get; set; }

    public uint Version { get; set; }
}

/// <summary>
/// An immutable stored file (table <c>document_files</c>, append-only): the original PDF or the text extraction of
/// one run. The bytes live in the document file store under <see cref="StorageKey"/>, never in PostgreSQL.
/// </summary>
public sealed class DocumentFileEntity
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public DocumentFileKind Kind { get; set; }

    /// <summary>Relative, content-addressed key in the file store (never a client-supplied name).</summary>
    public string StorageKey { get; set; } = string.Empty;

    /// <summary>Lower-case hex SHA-256 of the stored bytes.</summary>
    public string Sha256 { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public string ContentType { get; set; } = string.Empty;

    public int? PageCount { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A queued processing job for the Worker (table <c>processing_jobs</c>), claimed with <c>FOR UPDATE SKIP LOCKED</c>.</summary>
public sealed class ProcessingJobEntity
{
    public long Id { get; set; }

    public Guid DocumentId { get; set; }

    public ProcessingJobStatus Status { get; set; } = ProcessingJobStatus.Pending;

    public int AttemptCount { get; set; }

    /// <summary>Earliest time the job may be claimed (retry back-off).</summary>
    public DateTimeOffset AvailableAt { get; set; }

    public string? LockedBy { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    public string? LastErrorCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

/// <summary>
/// The original purchase-order extraction of one run (table <c>extraction_results</c>, append-only). <see cref="Result"/>
/// is the exact <c>PurchaseOrderExtractionJson</c> document; it is never changed by corrections.
/// </summary>
public sealed class ExtractionResultEntity
{
    /// <summary>The extraction result id (<c>PurchaseOrderExtractionResult.Id</c>).</summary>
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    /// <summary>1 for the first run; reprocessing adds a new row with the next number.</summary>
    public int Sequence { get; set; }

    public PurchaseOrderExtractionStatus ExtractionStatus { get; set; }

    /// <summary>JSON (jsonb): the serialised extraction result.</summary>
    public string Result { get; set; } = string.Empty;

    /// <summary>The text extraction (words) of the same run, which evidence word references resolve against.</summary>
    public Guid? TextExtractionFileId { get; set; }

    /// <summary>JSON (jsonb): application and engine versions, language data and layout profile used.</summary>
    public string? EngineInfo { get; set; }

    public ValidationOutcome? ValidationOutcome { get; set; }

    public int WarningCount { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
