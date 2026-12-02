using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Documents.Processing;

/// <summary>A stored, immutable file (row of <c>document_files</c>).</summary>
public sealed record StoredDocumentFile(
    Guid Id,
    DocumentFileKind Kind,
    string StorageKey,
    string Sha256,
    long SizeBytes,
    string ContentType,
    int? PageCount,
    DateTimeOffset CreatedAt);

/// <summary>A newly uploaded document: its original PDF is already in the file store.</summary>
public sealed record NewDocument(Guid DocumentId, string OriginalFileName, Guid? UploadedBy, DateTimeOffset UploadedAt, StoredDocumentFile OriginalPdf);

/// <summary>
/// The outcome of an upload. <c>DuplicateOfDocumentIds</c> lists earlier documents with byte-identical PDFs (the
/// upload is still accepted).
/// </summary>
public sealed record DocumentUploadResult(
    Guid DocumentId,
    string FileName,
    DocumentProcessingStatus ProcessingStatus,
    string Sha256,
    long SizeBytes,
    IReadOnlyList<Guid> DuplicateOfDocumentIds);

/// <summary>Processing state of a document, for polling after upload.</summary>
public sealed record DocumentProcessingState(
    Guid DocumentId,
    string OriginalFileName,
    DocumentProcessingStatus ProcessingStatus,
    string? ProcessingErrorCode,
    DocumentReviewStatus? ReviewStatus,
    DocumentIntegrationStatus IntegrationStatus,
    CustomerMatchStatus CustomerMatchStatus,
    DateTimeOffset UploadedAt,
    DateTimeOffset? ProcessedAt,
    int AttemptCount);

/// <summary>A processing job claimed by a worker (status Running, leased until <see cref="LockedUntil"/>).</summary>
public sealed record ClaimedProcessingJob(
    long JobId,
    Guid DocumentId,
    int AttemptCount,
    DateTimeOffset LockedUntil,
    string OriginalFileName,
    StoredDocumentFile OriginalPdf);

/// <summary>An enabled customer identification mapping of an active customer.</summary>
public sealed record CustomerMapping(Guid CustomerId, string SourceField, CustomerMatchType MatchType, string NormalizedMatchValue, int Priority);

/// <summary>Everything a successful processing run persists, in one transaction.</summary>
public sealed record ProcessedDocument(
    long JobId,
    Guid DocumentId,
    Guid ExtractionId,
    PurchaseOrderExtractionStatus ExtractionStatus,
    string ExtractionJson,
    PurchaseOrderExtractionResultDto Extraction,
    ValidationOutcome? ValidationOutcome,
    int WarningCount,
    string EngineInfoJson,
    StoredDocumentFile TextExtraction,
    DocumentReviewStatus InitialReviewStatus,
    CustomerMatchStatus CustomerMatchStatus,
    Guid? CustomerId,
    double? MinOcrConfidence,
    double? MeanOcrConfidence,
    DateTimeOffset ProcessedAt);
