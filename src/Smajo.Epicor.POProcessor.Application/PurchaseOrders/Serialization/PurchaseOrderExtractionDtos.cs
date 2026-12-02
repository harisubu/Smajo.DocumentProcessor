using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;

// Serialisable contract of a purchase-order extraction result (future API responses and persistence).
// Conventions: camelCase names; every property is always written (null when absent); enums as strings;
// dates as ISO "yyyy-MM-dd" (DateOnly) and timestamps as ISO 8601 with offset; decimal values (amounts, quantities,
// percentages) as invariant strings such as "1375.00", which keeps the exact value and scale for every client.

public sealed record PurchaseOrderExtractionResultDto(
    Guid Id,
    Guid? DocumentId,
    PurchaseOrderExtractionStatus Status,
    PurchaseOrderDto? PurchaseOrder,
    IReadOnlyList<LineItemRowDto> LineItemRows,
    IReadOnlyList<FieldCandidateDto> Candidates,
    IReadOnlyList<FieldResolutionDto> Resolutions,
    IReadOnlyList<FieldStateDto>? FieldStates,
    IReadOnlyList<ExtractionWarningDto> Warnings,
    ValidationReportDto? Validation,
    ExtractionFailureDto? Failure,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt);

public sealed record PurchaseOrderDto(PurchaseOrderHeaderDto Header, IReadOnlyList<PurchaseOrderLineItemDto> LineItems);

public sealed record PurchaseOrderHeaderDto(
    string? PurchaseOrderNumber,
    DateOnly? OrderDate,
    string? RevisionNumber,
    PurchaseOrderDocumentType DocumentType,
    string? Currency,
    PartyDto? Supplier,
    PartyDto? Buyer,
    PartyDto? BuyerContact,
    PostalAddressDto? BillToAddress,
    PostalAddressDto? ShipToAddress,
    PostalAddressDto? DeliveryAddress,
    string? PaymentTerms,
    string? DeliveryTerms,
    DateOnly? RequestedDeliveryDate,
    DateOnly? ExpectedDeliveryDate,
    MoneyDto? Subtotal,
    MoneyDto? DiscountAmount,
    MoneyDto? TaxAmount,
    MoneyDto? FreightAmount,
    MoneyDto? OtherCharges,
    MoneyDto? GrandTotal,
    string? Remarks,
    DateOnly? RevisionDate = null,
    string? ShippingMethod = null);

/// <summary>
/// A line item. <c>PricingQuantity</c> is the quantity the unit price refers to ("45.00/100" → "100") as an invariant
/// decimal string, null when not printed.
/// </summary>
public sealed record PurchaseOrderLineItemDto(
    string? LineNumber,
    string? ItemCode,
    string? ItemRevision,
    string? SupplierItemCode,
    string? Description,
    string? Quantity,
    string? UnitOfMeasure,
    MoneyDto? UnitPrice,
    string? PricingQuantity,
    MoneyDto? DiscountAmount,
    string? DiscountPercent,
    string? TaxRatePercent,
    MoneyDto? TaxAmount,
    MoneyDto? LineAmount,
    DateOnly? DeliveryDate,
    IReadOnlyList<LineItemReferenceDto> References,
    IReadOnlyList<PurchaseOrderReleaseDto>? Releases = null);

public sealed record LineItemReferenceDto(string Name, string Value);

/// <summary>Track F: one release of a line item; <c>Quantity</c> as an invariant decimal string.</summary>
public sealed record PurchaseOrderReleaseDto(string? ReleaseNumber, DateOnly? DueDate, string? Quantity, string? UnitOfMeasure, string? Status);

/// <summary>Row-level provenance of <c>lineItems[Index]</c>: the row's words and envelope on each page it occupies.</summary>
public sealed record LineItemRowDto(int Index, IReadOnlyList<LineItemRowRegionDto> Regions);

public sealed record LineItemRowRegionDto(int PageNumber, IReadOnlyList<WordReferenceDto> Words, NormalizedBoxDto? BoundingBox);

/// <param name="Amount">Exact decimal as an invariant string, for example "1375.00".</param>
/// <param name="Currency">ISO 4217 code, or null when the amount has no explicit currency.</param>
public sealed record MoneyDto(string Amount, string? Currency);

public sealed record PartyDto(
    string? Name,
    PostalAddressDto? Address,
    string? TaxRegistrationId,
    string? Email,
    string? Phone,
    string? ExternalId);

public sealed record PostalAddressDto(
    string? OriginalText,
    IReadOnlyList<string> Lines,
    string? City,
    string? Region,
    string? PostalCode,
    string? Country,
    string? CountryCode);

/// <summary><c>ExtractionConfidence</c>: The strategy's confidence (0..1), or null when not provided. Not OCR confidence.</summary>
public sealed record FieldCandidateDto(
    Guid Id,
    string Field,
    FieldValueDto Value,
    string? RawText,
    IReadOnlyList<FieldEvidenceDto> Evidence,
    string StrategyId,
    double? ExtractionConfidence);

/// <summary>A typed value: exactly the member matching <see cref="Kind"/> is set, all others are null.</summary>
public sealed record FieldValueDto(
    FieldValueKind Kind,
    string? Text,
    DateOnly? Date,
    string? Decimal,
    MoneyDto? Money,
    string? Currency,
    PostalAddressDto? Address,
    PurchaseOrderDocumentType? DocumentType);

/// <summary><c>OcrConfidence</c>: Lowest OCR engine confidence (0..1) of the referenced OCR words; null when not applicable or unknown.</summary>
public sealed record FieldEvidenceDto(
    int PageNumber,
    string SourceText,
    IReadOnlyList<WordReferenceDto> Words,
    IReadOnlyList<ExtractionMethod> ExtractionMethods,
    NormalizedBoxDto? BoundingBox,
    double? OcrConfidence,
    string? StrategyId,
    Guid? DocumentId,
    DateTimeOffset? CreatedAt);

public sealed record WordReferenceDto(int PageNumber, int WordIndex);

/// <summary>Box in the Phase 2 normalised page space (top-left origin, 0..1).</summary>
public sealed record NormalizedBoxDto(double X, double Y, double Width, double Height, bool IsClipped);

/// <summary><c>SelectedCandidateId</c>: Derived from <see cref="Decisions"/>; informational (ignored when reading).</summary>
public sealed record FieldResolutionDto(
    string Field,
    FieldResolutionOutcome Outcome,
    Guid? SelectedCandidateId,
    IReadOnlyList<CandidateDecisionDto> Decisions,
    string Explanation,
    string? ResolvedBy);

public sealed record CandidateDecisionDto(Guid CandidateId, CandidateDecisionStatus Status, string? Reason);

public sealed record ExtractionWarningDto(string Code, string Message, string? Field, int? PageNumber);

/// <summary>
/// The business state of one field (Extracted, LowConfidence, Ambiguous, Missing, Rejected) with the OCR confidence of
/// the selected value. Derived from resolutions, candidates and warnings; informational (ignored when reading).
/// </summary>
public sealed record FieldStateDto(string Field, FieldExtractionState State, double? OcrConfidence);

/// <summary><c>Outcome</c>: Derived from <see cref="Issues"/>; informational (ignored when reading).</summary>
public sealed record ValidationReportDto(ValidationOutcome Outcome, IReadOnlyList<ValidationIssueDto> Issues);

public sealed record ValidationIssueDto(string Code, ValidationCategory Category, ValidationSeverity Severity, string Message, string? Field);

public sealed record ExtractionFailureDto(string Code, string Message);
