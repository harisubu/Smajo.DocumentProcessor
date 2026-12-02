using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.Application.Documents.Retrieval;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.API.Contracts;

/// <summary>
/// Query string of <c>GET /api/documents</c>. Status filters may be repeated (<c>?reviewStatus=PendingReview&amp;reviewStatus=NeedsCorrection</c>).
/// </summary>
public sealed class DocumentListRequest
{
    /// <summary>Contains-search in file name, customer PO number, buyer, supplier and customer name (max 100 characters).</summary>
    [FromQuery(Name = "search")]
    public string? Search { get; init; }

    [FromQuery(Name = "processingStatus")]
    public DocumentProcessingStatus[]? ProcessingStatus { get; init; }

    [FromQuery(Name = "reviewStatus")]
    public DocumentReviewStatus[]? ReviewStatus { get; init; }

    [FromQuery(Name = "integrationStatus")]
    public DocumentIntegrationStatus[]? IntegrationStatus { get; init; }

    [FromQuery(Name = "customerMatchStatus")]
    public CustomerMatchStatus[]? CustomerMatchStatus { get; init; }

    [FromQuery(Name = "customerId")]
    public Guid? CustomerId { get; init; }

    /// <summary>Uploaded at or after (ISO 8601).</summary>
    [FromQuery(Name = "uploadedFrom")]
    public DateTimeOffset? UploadedFrom { get; init; }

    /// <summary>Uploaded before (exclusive, ISO 8601).</summary>
    [FromQuery(Name = "uploadedTo")]
    public DateTimeOffset? UploadedTo { get; init; }

    [FromQuery(Name = "orderDateFrom")]
    public DateOnly? OrderDateFrom { get; init; }

    /// <summary>Inclusive.</summary>
    [FromQuery(Name = "orderDateTo")]
    public DateOnly? OrderDateTo { get; init; }

    [FromQuery(Name = "isCorrected")]
    public bool? IsCorrected { get; init; }

    /// <summary>Only documents whose lowest field OCR confidence is below this value (0..1).</summary>
    [FromQuery(Name = "ocrConfidenceBelow")]
    public double? OcrConfidenceBelow { get; init; }

    [FromQuery(Name = "includeArchived")]
    public bool IncludeArchived { get; init; }

    [FromQuery(Name = "sort")]
    public DocumentSortField Sort { get; init; } = DocumentSortField.UploadedAt;

    [FromQuery(Name = "direction")]
    public SortDirection Direction { get; init; } = SortDirection.Descending;

    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    public int Page { get; init; } = 1;

    /// <summary>1 to 100, default 25.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; init; } = DocumentSearchQuery.DefaultPageSize;

    public DocumentSearchQuery ToQuery() => new()
    {
        Search = Search,
        ProcessingStatuses = ProcessingStatus ?? [],
        ReviewStatuses = ReviewStatus ?? [],
        IntegrationStatuses = IntegrationStatus ?? [],
        CustomerMatchStatuses = CustomerMatchStatus ?? [],
        CustomerId = CustomerId,
        UploadedFrom = UploadedFrom,
        UploadedTo = UploadedTo,
        OrderDateFrom = OrderDateFrom,
        OrderDateTo = OrderDateTo,
        IsCorrected = IsCorrected,
        OcrConfidenceBelow = OcrConfidenceBelow,
        IncludeArchived = IncludeArchived,
        Sort = Sort,
        Direction = Direction,
        Page = Page,
        PageSize = PageSize,
    };
}
