using Smajo.Epicor.POProcessor.Application.Documents.Serialization;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Documents.Retrieval;

// Phase 1E read models. They are the API response contracts (camelCase JSON, enums as strings). Amounts are invariant
// decimal strings ("1375.00") so the printed scale survives every client, as in the extraction contract.

/// <summary>Sortable columns of the document list.</summary>
public enum DocumentSortField
{
    UploadedAt = 1,
    StatusChangedAt = 2,
    PurchaseOrderNumber = 3,
    OrderDate = 4,
    BuyerName = 5,
    FileName = 6,
    MinOcrConfidence = 7,
}

public enum SortDirection
{
    Ascending = 1,
    Descending = 2,
}

/// <summary>Filters, sort and paging of <c>GET /api/documents</c>. Empty status lists mean "any".</summary>
public sealed record DocumentSearchQuery
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;

    /// <summary>Contains-search (case-insensitive) in file name, customer PO number, buyer, supplier and customer name.</summary>
    public string? Search { get; init; }

    public IReadOnlyList<DocumentProcessingStatus> ProcessingStatuses { get; init; } = [];

    public IReadOnlyList<DocumentReviewStatus> ReviewStatuses { get; init; } = [];

    public IReadOnlyList<DocumentIntegrationStatus> IntegrationStatuses { get; init; } = [];

    public IReadOnlyList<CustomerMatchStatus> CustomerMatchStatuses { get; init; } = [];

    public Guid? CustomerId { get; init; }

    public DateTimeOffset? UploadedFrom { get; init; }

    /// <summary>Exclusive upper bound.</summary>
    public DateTimeOffset? UploadedTo { get; init; }

    public DateOnly? OrderDateFrom { get; init; }

    /// <summary>Inclusive upper bound.</summary>
    public DateOnly? OrderDateTo { get; init; }

    public bool? IsCorrected { get; init; }

    /// <summary>Only documents whose lowest field OCR confidence is below this value (0..1).</summary>
    public double? OcrConfidenceBelow { get; init; }

    public bool IncludeArchived { get; init; }

    public DocumentSortField Sort { get; init; } = DocumentSortField.UploadedAt;

    public SortDirection Direction { get; init; } = SortDirection.Descending;

    /// <summary>1-based.</summary>
    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = DefaultPageSize;
}

/// <summary>One row of the document list (review queue).</summary>
public sealed record DocumentListItem(
    Guid DocumentId,
    string FileName,
    DocumentProcessingStatus ProcessingStatus,
    DocumentReviewStatus? ReviewStatus,
    DocumentIntegrationStatus IntegrationStatus,
    CustomerMatchStatus CustomerMatchStatus,
    Guid? CustomerId,
    string? CustomerName,
    string? PurchaseOrderNumber,
    DateOnly? OrderDate,
    string? BuyerName,
    string? SupplierName,
    string? Currency,
    string? GrandTotalAmount,
    string? GrandTotalCurrency,
    int LineCount,
    bool IsCorrected,
    int CorrectionCount,
    double? MinOcrConfidence,
    DateTimeOffset UploadedAt,
    DateTimeOffset? ProcessedAt,
    DateTimeOffset StatusChangedAt,
    bool IsArchived);

/// <summary>Review actions a document offers to the current user (names used in <c>allowedActions</c>).</summary>
public static class DocumentActions
{
    public const string Correct = "correct";
    public const string RequestCorrection = "requestCorrection";
    public const string Approve = "approve";
    public const string Reject = "reject";
}

/// <summary>Why an action the user could otherwise perform is currently not allowed (business rule, not permission).</summary>
public sealed record ActionBlocker(string Action, string Code, string Message);

public sealed record DocumentFileInfo(Guid FileId, string ContentType, long SizeBytes, string Sha256, int? PageCount, DateTimeOffset CreatedAt);

public sealed record ExtractionSummary(
    Guid ExtractionId,
    int Sequence,
    PurchaseOrderExtractionStatus Status,
    ValidationOutcome? ValidationOutcome,
    int WarningCount,
    DateTimeOffset CreatedAt);

public sealed record UserReference(Guid UserId, string? DisplayName);

/// <summary>
/// Document detail. <c>ETag</c> (also sent as the HTTP <c>ETag</c> header) changes with every change of the document;
/// Phase 1F commands require it in <c>If-Match</c>.
/// </summary>
public sealed record DocumentDetail(
    Guid DocumentId,
    string FileName,
    DocumentProcessingStatus ProcessingStatus,
    string? ProcessingErrorCode,
    DocumentReviewStatus? ReviewStatus,
    DocumentIntegrationStatus IntegrationStatus,
    CustomerMatchStatus CustomerMatchStatus,
    Guid? CustomerId,
    string? CustomerName,
    string? PurchaseOrderNumber,
    DateOnly? OrderDate,
    string? BuyerName,
    string? SupplierName,
    string? Currency,
    string? GrandTotalAmount,
    string? GrandTotalCurrency,
    int LineCount,
    bool IsCorrected,
    int CorrectionCount,
    double? MinOcrConfidence,
    double? MeanOcrConfidence,
    UserReference? UploadedBy,
    DateTimeOffset UploadedAt,
    DateTimeOffset? ProcessedAt,
    DateTimeOffset StatusChangedAt,
    UserReference? ApprovedBy,
    DateTimeOffset? ApprovedAt,
    UserReference? RejectedBy,
    DateTimeOffset? RejectedAt,
    bool IsArchived,
    DocumentFileInfo? OriginalFile,
    ExtractionSummary? CurrentExtraction,
    IReadOnlyList<string> AllowedActions,
    IReadOnlyList<ActionBlocker> ActionBlockers,
    string ETag);

/// <summary>A page of the stored text extraction, without its words.</summary>
public sealed record PageSummary(
    int PageNumber,
    double Width,
    double Height,
    int Rotation,
    ExtractionMethod ExtractionMethod,
    int WordCount,
    PageContentType ContentType,
    PageOcrStatus OcrStatus,
    double? OcrMeanConfidence);

public sealed record DocumentPages(
    Guid DocumentId,
    Guid ExtractionId,
    int PageCount,
    ExtractionMethod ExtractionMethod,
    DocumentContentType ContentType,
    IReadOnlyList<PageSummary> Pages);

/// <summary>The original extraction run: metadata plus the unchanged extraction result.</summary>
public sealed record DocumentExtraction(
    Guid ExtractionId,
    Guid DocumentId,
    int Sequence,
    PurchaseOrderExtractionStatus Status,
    ValidationOutcome? ValidationOutcome,
    int WarningCount,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset CreatedAt,
    System.Text.Json.JsonElement? EngineInfo,
    PurchaseOrderExtractionResultDto Result);

/// <summary>Where the current value of a field comes from.</summary>
public enum FieldValueSource
{
    /// <summary>The value read by extraction (unchanged).</summary>
    Extraction = 1,

    /// <summary>A recorded user correction.</summary>
    Correction = 2,

    /// <summary>The field has no value.</summary>
    None = 3,
}

public sealed record FieldCorrectionInfo(Guid CorrectedBy, DateTimeOffset CorrectedAt, string Comment, Guid? SourceCandidateId);

/// <summary>
/// One field of the current purchase order for review: current and original value, where the value comes from, the
/// extraction state (Extracted, LowConfidence, Ambiguous, Missing, Rejected), OCR confidence and the evidence of the
/// selected candidate. <c>State</c> is the extraction state; a correction is visible through <c>Source</c>. <c>IsEditable</c> is false for
/// line-item and release fields, which are read-only (decision D12).
/// </summary>
public sealed record FieldView(
    string Field,
    int? LineIndex,
    int? ReleaseIndex,
    FieldValueKind Kind,
    bool IsEditable,
    FieldValueDto? Value,
    FieldValueDto? OriginalValue,
    FieldValueSource Source,
    FieldExtractionState? State,
    double? OcrConfidence,
    Guid? SelectedCandidateId,
    int CandidateCount,
    IReadOnlyList<FieldEvidenceDto> Evidence,
    FieldCorrectionInfo? LastCorrection);

/// <summary>The current purchase order (after corrections) with per-field review information.</summary>
public sealed record CurrentPurchaseOrder(
    Guid DocumentId,
    Guid BaselineExtractionId,
    bool IsCorrected,
    DateTimeOffset UpdatedAt,
    PurchaseOrderDto PurchaseOrder,
    IReadOnlyList<FieldView> Fields,
    IReadOnlyList<LineItemRowDto> LineItemRows,
    string ETag);

public sealed record CandidateView(
    Guid CandidateId,
    FieldValueDto Value,
    string? RawText,
    string StrategyId,
    double? ExtractionConfidence,
    double? OcrConfidence,
    CandidateDecisionStatus? Decision,
    string? DecisionReason,
    bool IsSelected,
    IReadOnlyList<FieldEvidenceDto> Evidence);

public sealed record FieldCandidates(
    Guid DocumentId,
    Guid ExtractionId,
    string Field,
    FieldExtractionState? State,
    FieldResolutionOutcome? Outcome,
    string? Explanation,
    Guid? SelectedCandidateId,
    IReadOnlyList<CandidateView> Candidates);

/// <summary>An opened original PDF. The caller disposes <see cref="Content"/>.</summary>
public sealed record DocumentFileContent(Stream Content, string FileName, string ContentType, long SizeBytes, string Sha256);

/// <summary>A page selection of the stored text extraction (words included).</summary>
public sealed record DocumentText(Guid DocumentId, Guid ExtractionId, ExtractTextResponse Text);
