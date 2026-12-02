using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;

/// <summary>
/// Maps <see cref="PurchaseOrderExtractionResult"/> to and from its serialisable contract and reads/writes it as JSON.
/// Reading re-creates the domain objects, so every invariant is validated again.
/// </summary>
public static class PurchaseOrderExtractionJson
{
    private const NumberStyles InvariantDecimal = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    /// <summary>
    /// camelCase, string enums (including <c>"OCR"</c>), nulls always written, ISO dates; not indented.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static string Serialize(PurchaseOrderExtractionResult result) => JsonSerializer.Serialize(ToDto(result), Options);

    /// <exception cref="JsonException">The JSON is malformed.</exception>
    /// <exception cref="Domain.Common.DomainException">The data violates a domain invariant.</exception>
    public static PurchaseOrderExtractionResult Deserialize(string json) =>
        FromDto(JsonSerializer.Deserialize<PurchaseOrderExtractionResultDto>(json, Options)
            ?? throw new JsonException("The JSON does not contain an extraction result."));

    public static PurchaseOrderExtractionResultDto ToDto(PurchaseOrderExtractionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new PurchaseOrderExtractionResultDto(
            result.Id.Value,
            result.DocumentId?.Value,
            result.Status,
            result.PurchaseOrder is null ? null : ToDto(result.PurchaseOrder),
            result.LineItemRows.Select(row => new LineItemRowDto(
                row.Index,
                row.Regions.Select(region => new LineItemRowRegionDto(
                    region.PageNumber,
                    region.Words.Select(word => new WordReferenceDto(word.PageNumber, word.WordIndex)).ToList(),
                    ToDto(region.BoundingBox))).ToList())).ToList(),
            result.Candidates.Select(ToDto).ToList(),
            result.Resolutions.Select(ToDto).ToList(),
            FieldStates.Derive(result).Select(state => new FieldStateDto(state.Field.Value, state.State, state.OcrConfidence)).ToList(),
            result.Warnings.Select(warning => new ExtractionWarningDto(warning.Code, warning.Message, warning.Field?.Value, warning.PageNumber)).ToList(),
            result.Validation is null ? null : ToDto(result.Validation),
            result.Failure is null ? null : new ExtractionFailureDto(result.Failure.Code, result.Failure.Message),
            result.StartedAt,
            result.FinishedAt);
    }

    public static PurchaseOrderExtractionResult FromDto(PurchaseOrderExtractionResultDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return PurchaseOrderExtractionResult.Restore(
            new PurchaseOrderExtractionId(dto.Id),
            dto.DocumentId is { } documentId ? new DocumentId(documentId) : null,
            dto.Status,
            dto.PurchaseOrder is null ? null : FromDto(dto.PurchaseOrder),
            (dto.Candidates ?? []).Select(FromDto).ToList(),
            (dto.Resolutions ?? []).Select(FromDto).ToList(),
            (dto.Warnings ?? []).Select(warning => new ExtractionWarning(warning.Code, warning.Message, Field(warning.Field), warning.PageNumber)).ToList(),
            dto.Validation is null ? null : new ValidationReport((dto.Validation.Issues ?? []).Select(FromDto).ToList()),
            dto.Failure is null ? null : new ExtractionFailure(dto.Failure.Code, dto.Failure.Message),
            dto.StartedAt,
            dto.FinishedAt,
            (dto.LineItemRows ?? []).Select(row => new LineItemRow(
                row.Index,
                (row.Regions ?? []).Select(region => new LineItemRowRegion(
                    region.PageNumber,
                    (region.Words ?? []).Select(word => new WordReference(word.PageNumber, word.WordIndex)).ToList(),
                    FromDto(region.BoundingBox))).ToList())).ToList());
    }

    private static NormalizedBoxDto? ToDto(NormalizedBoundingBox? box) =>
        box is null ? null : new NormalizedBoxDto(box.X, box.Y, box.Width, box.Height, box.IsClipped);

    private static NormalizedBoundingBox? FromDto(NormalizedBoxDto? box) =>
        box is null ? null : new NormalizedBoundingBox(box.X, box.Y, box.Width, box.Height, box.IsClipped);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly();
        return options;
    }

    private static PurchaseOrderDto ToDto(PurchaseOrder purchaseOrder)
    {
        var header = purchaseOrder.Header;
        return new PurchaseOrderDto(
            new PurchaseOrderHeaderDto(
                header.PurchaseOrderNumber,
                header.OrderDate,
                header.RevisionNumber,
                header.DocumentType,
                header.Currency?.Value,
                ToDto(header.Supplier),
                ToDto(header.Buyer),
                ToDto(header.BuyerContact),
                ToDto(header.BillToAddress),
                ToDto(header.ShipToAddress),
                ToDto(header.DeliveryAddress),
                header.PaymentTerms,
                header.DeliveryTerms,
                header.RequestedDeliveryDate,
                header.ExpectedDeliveryDate,
                ToDto(header.Subtotal),
                ToDto(header.DiscountAmount),
                ToDto(header.TaxAmount),
                ToDto(header.FreightAmount),
                ToDto(header.OtherCharges),
                ToDto(header.GrandTotal),
                header.Remarks,
                header.RevisionDate,
                header.ShippingMethod),
            purchaseOrder.LineItems.Select(line => new PurchaseOrderLineItemDto(
                line.LineNumber,
                line.ItemCode,
                line.ItemRevision,
                line.SupplierItemCode,
                line.Description,
                DecimalText(line.Quantity),
                line.UnitOfMeasure,
                ToDto(line.UnitPrice),
                DecimalText(line.PricingQuantity),
                ToDto(line.DiscountAmount),
                DecimalText(line.DiscountPercent),
                DecimalText(line.TaxRatePercent),
                ToDto(line.TaxAmount),
                ToDto(line.LineAmount),
                line.DeliveryDate,
                line.References.Select(reference => new LineItemReferenceDto(reference.Name, reference.Value)).ToList(),
                line.Releases.Select(release => new PurchaseOrderReleaseDto(
                    release.ReleaseNumber, release.DueDate, DecimalText(release.Quantity), release.UnitOfMeasure, release.Status)).ToList())).ToList());
    }

    /// <summary>Re-creates the domain purchase order (all invariants validated) from its contract.</summary>
    public static PurchaseOrder ToPurchaseOrder(PurchaseOrderDto dto) => FromDto(dto);

    /// <summary>The contract of one typed field value.</summary>
    public static FieldValueDto ToFieldValueDto(FieldValue value) => ToDto(value);

    /// <summary>Re-creates a typed field value (validated) from its contract.</summary>
    /// <exception cref="JsonException">The member matching <c>kind</c> is missing.</exception>
    public static FieldValue ToFieldValue(FieldValueDto dto) => FromDto(dto);

    /// <summary>The contract of a domain purchase order.</summary>
    public static PurchaseOrderDto ToPurchaseOrderDto(PurchaseOrder purchaseOrder) => ToDto(purchaseOrder);

    private static PurchaseOrder FromDto(PurchaseOrderDto dto)
    {
        var header = dto.Header ?? throw new JsonException("A purchase order needs a header object.");
        return new PurchaseOrder(
            new PurchaseOrderHeader
            {
                PurchaseOrderNumber = header.PurchaseOrderNumber,
                OrderDate = header.OrderDate,
                RevisionNumber = header.RevisionNumber,
                DocumentType = header.DocumentType,
                Currency = Currency(header.Currency),
                Supplier = FromDto(header.Supplier),
                Buyer = FromDto(header.Buyer),
                BuyerContact = FromDto(header.BuyerContact),
                BillToAddress = FromDto(header.BillToAddress),
                ShipToAddress = FromDto(header.ShipToAddress),
                DeliveryAddress = FromDto(header.DeliveryAddress),
                PaymentTerms = header.PaymentTerms,
                DeliveryTerms = header.DeliveryTerms,
                RequestedDeliveryDate = header.RequestedDeliveryDate,
                ExpectedDeliveryDate = header.ExpectedDeliveryDate,
                Subtotal = FromDto(header.Subtotal),
                DiscountAmount = FromDto(header.DiscountAmount),
                TaxAmount = FromDto(header.TaxAmount),
                FreightAmount = FromDto(header.FreightAmount),
                OtherCharges = FromDto(header.OtherCharges),
                GrandTotal = FromDto(header.GrandTotal),
                Remarks = header.Remarks,
                RevisionDate = header.RevisionDate,
                ShippingMethod = header.ShippingMethod,
            },
            (dto.LineItems ?? []).Select(line => new PurchaseOrderLineItem
            {
                LineNumber = line.LineNumber,
                ItemCode = line.ItemCode,
                ItemRevision = line.ItemRevision,
                SupplierItemCode = line.SupplierItemCode,
                Description = line.Description,
                Quantity = ParseDecimal(line.Quantity),
                UnitOfMeasure = line.UnitOfMeasure,
                UnitPrice = FromDto(line.UnitPrice),
                PricingQuantity = ParseDecimal(line.PricingQuantity),
                DiscountAmount = FromDto(line.DiscountAmount),
                DiscountPercent = ParseDecimal(line.DiscountPercent),
                TaxRatePercent = ParseDecimal(line.TaxRatePercent),
                TaxAmount = FromDto(line.TaxAmount),
                LineAmount = FromDto(line.LineAmount),
                DeliveryDate = line.DeliveryDate,
                References = (line.References ?? []).Select(reference => new LineItemReference(reference.Name, reference.Value)).ToList(),
                Releases = (line.Releases ?? []).Select(release => new PurchaseOrderRelease
                {
                    ReleaseNumber = release.ReleaseNumber,
                    DueDate = release.DueDate,
                    Quantity = ParseDecimal(release.Quantity),
                    UnitOfMeasure = release.UnitOfMeasure,
                    Status = release.Status,
                }).ToList(),
            }).ToList());
    }

    private static FieldCandidateDto ToDto(FieldCandidate candidate) => new(
        candidate.Id.Value,
        candidate.Field.Value,
        ToDto(candidate.Value),
        candidate.RawText,
        candidate.Evidence.Select(ToDto).ToList(),
        candidate.StrategyId.Value,
        candidate.Confidence?.Value);

    private static FieldCandidate FromDto(FieldCandidateDto dto) => new(
        new CandidateId(dto.Id),
        FieldPath.Parse(dto.Field),
        FromDto(dto.Value ?? throw new JsonException("A candidate needs a value.")),
        (dto.Evidence ?? []).Select(FromDto).ToList(),
        new ExtractionStrategyId(dto.StrategyId),
        dto.ExtractionConfidence is { } confidence ? new ExtractionConfidence(confidence) : null,
        dto.RawText);

    private static FieldValueDto ToDto(FieldValue value) => new(
        value.Kind,
        value.Text,
        value.Date,
        DecimalText(value.Decimal),
        ToDto(value.Money),
        value.Currency?.Value,
        ToDto(value.Address),
        value.DocumentType);

    private static FieldValue FromDto(FieldValueDto dto) => dto.Kind switch
    {
        FieldValueKind.Text => FieldValue.FromText(dto.Text ?? throw Missing("text")),
        FieldValueKind.Date => FieldValue.FromDate(dto.Date ?? throw Missing("date")),
        FieldValueKind.Decimal => FieldValue.FromDecimal(ParseDecimal(dto.Decimal) ?? throw Missing("decimal")),
        FieldValueKind.Money => FieldValue.FromMoney(FromDto(dto.Money) ?? throw Missing("money")),
        FieldValueKind.Currency => FieldValue.FromCurrency(Currency(dto.Currency) ?? throw Missing("currency")),
        FieldValueKind.Address => FieldValue.FromAddress(FromDto(dto.Address) ?? throw Missing("address")),
        FieldValueKind.DocumentType => FieldValue.FromDocumentType(dto.DocumentType ?? throw Missing("documentType")),
        _ => throw new JsonException("Unknown field value kind."),
    };

    private static FieldEvidenceDto ToDto(FieldEvidence evidence) => new(
        evidence.PageNumber,
        evidence.SourceText,
        evidence.Words.Select(word => new WordReferenceDto(word.PageNumber, word.WordIndex)).ToList(),
        evidence.ExtractionMethods,
        evidence.BoundingBox is { } box ? new NormalizedBoxDto(box.X, box.Y, box.Width, box.Height, box.IsClipped) : null,
        evidence.OcrConfidence,
        evidence.StrategyId?.Value,
        evidence.DocumentId?.Value,
        evidence.CreatedAt);

    private static FieldEvidence FromDto(FieldEvidenceDto dto) => new(
        dto.PageNumber,
        dto.SourceText,
        (dto.Words ?? []).Select(word => new WordReference(word.PageNumber, word.WordIndex)).ToList(),
        dto.ExtractionMethods ?? [],
        dto.BoundingBox is { } box ? new NormalizedBoundingBox(box.X, box.Y, box.Width, box.Height, box.IsClipped) : null,
        dto.OcrConfidence,
        dto.StrategyId is null ? null : new ExtractionStrategyId(dto.StrategyId),
        dto.DocumentId is { } documentId ? new DocumentId(documentId) : null,
        dto.CreatedAt);

    private static FieldResolutionDto ToDto(FieldResolution resolution) => new(
        resolution.Field.Value,
        resolution.Outcome,
        resolution.SelectedCandidateId?.Value,
        resolution.Decisions.Select(decision => new CandidateDecisionDto(decision.CandidateId.Value, decision.Status, decision.Reason)).ToList(),
        resolution.Explanation,
        resolution.ResolvedBy?.Value);

    private static FieldResolution FromDto(FieldResolutionDto dto) => new(
        FieldPath.Parse(dto.Field),
        dto.Outcome,
        (dto.Decisions ?? []).Select(decision => new CandidateDecision(new CandidateId(decision.CandidateId), decision.Status, decision.Reason)).ToList(),
        dto.Explanation,
        dto.ResolvedBy is null ? null : new ExtractionStrategyId(dto.ResolvedBy));

    private static ValidationReportDto ToDto(ValidationReport report) => new(
        report.Outcome,
        report.Issues.Select(issue => new ValidationIssueDto(issue.Code, issue.Category, issue.Severity, issue.Message, issue.Field?.Value)).ToList());

    private static ValidationIssue FromDto(ValidationIssueDto dto) => new(dto.Code, dto.Category, dto.Severity, dto.Message, Field(dto.Field));

    private static MoneyDto? ToDto(Money? money) => money is null ? null : new MoneyDto(money.AmountText, money.Currency?.Value);

    private static Money? FromDto(MoneyDto? dto) =>
        dto is null ? null : new Money(ParseDecimal(dto.Amount) ?? throw Missing("amount"), Currency(dto.Currency));

    private static PartyDto? ToDto(Party? party) =>
        party is null ? null : new PartyDto(party.Name, ToDto(party.Address), party.TaxRegistrationId, party.Email, party.Phone, party.ExternalId);

    private static Party? FromDto(PartyDto? dto) => dto is null ? null : new Party
    {
        Name = dto.Name,
        Address = FromDto(dto.Address),
        TaxRegistrationId = dto.TaxRegistrationId,
        Email = dto.Email,
        Phone = dto.Phone,
        ExternalId = dto.ExternalId,
    };

    private static PostalAddressDto? ToDto(PostalAddress? address) => address is null
        ? null
        : new PostalAddressDto(address.OriginalText, address.Lines, address.City, address.Region, address.PostalCode, address.Country, address.CountryCode);

    private static PostalAddress? FromDto(PostalAddressDto? dto) => dto is null
        ? null
        : new PostalAddress(dto.OriginalText, dto.Lines ?? [], dto.City, dto.Region, dto.PostalCode, dto.Country, dto.CountryCode);

    private static CurrencyCode? Currency(string? code) => code is null ? null : CurrencyCode.Create(code);

    private static FieldPath? Field(string? path) => path is null ? null : FieldPath.Parse(path);

    private static string? DecimalText(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static decimal? ParseDecimal(string? text) =>
        text is null ? null
        : decimal.TryParse(text, InvariantDecimal, CultureInfo.InvariantCulture, out var value) ? value
        : throw new JsonException($"'{text}' is not an invariant decimal value.");

    private static JsonException Missing(string member) => new($"The field value is missing its '{member}' member.");
}
