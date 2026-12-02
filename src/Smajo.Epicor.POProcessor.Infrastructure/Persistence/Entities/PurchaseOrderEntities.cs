using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

// The CURRENT purchase-order values of a document: initialised from the extraction result, then changed only by
// recorded corrections. The original values stay in extraction_results. Amounts and quantities use PostgreSQL numeric
// without precision or scale, so the printed scale is preserved exactly (12.5 vs 12.50). Parties and addresses are
// stored as JSON in the PurchaseOrderExtractionJson DTO shapes (PartyDto, PostalAddressDto).

/// <summary>Current header values, one row per document (table <c>purchase_order_headers</c>).</summary>
public sealed class PurchaseOrderHeaderEntity
{
    public Guid DocumentId { get; set; }

    /// <summary>The extraction result these values were initialised from.</summary>
    public Guid BaselineExtractionId { get; set; }

    /// <summary>The customer PO number (current value).</summary>
    public string? PurchaseOrderNumber { get; set; }

    /// <summary>Trimmed, upper-case, whitespace-free <see cref="PurchaseOrderNumber"/> for duplicate detection and search.</summary>
    public string? NormalizedPurchaseOrderNumber { get; set; }

    public DateOnly? OrderDate { get; set; }

    public string? RevisionNumber { get; set; }

    public DateOnly? RevisionDate { get; set; }

    public PurchaseOrderDocumentType DocumentType { get; set; } = PurchaseOrderDocumentType.Unknown;

    public string? Currency { get; set; }

    /// <summary>JSON (jsonb), <c>PartyDto</c>.</summary>
    public string? Supplier { get; set; }

    /// <summary>JSON (jsonb), <c>PartyDto</c>: the buyer, i.e. our customer.</summary>
    public string? Buyer { get; set; }

    /// <summary>JSON (jsonb), <c>PartyDto</c>.</summary>
    public string? BuyerContact { get; set; }

    /// <summary>Denormalised <c>buyer.name</c> for search and customer matching.</summary>
    public string? BuyerName { get; set; }

    /// <summary>Denormalised <c>supplier.name</c> for search.</summary>
    public string? SupplierName { get; set; }

    /// <summary>JSON (jsonb), <c>PostalAddressDto</c>.</summary>
    public string? BillToAddress { get; set; }

    /// <summary>JSON (jsonb), <c>PostalAddressDto</c>.</summary>
    public string? ShipToAddress { get; set; }

    /// <summary>JSON (jsonb), <c>PostalAddressDto</c>.</summary>
    public string? DeliveryAddress { get; set; }

    public string? PaymentTerms { get; set; }

    public string? DeliveryTerms { get; set; }

    public string? ShippingMethod { get; set; }

    public DateOnly? RequestedDeliveryDate { get; set; }

    public DateOnly? ExpectedDeliveryDate { get; set; }

    public decimal? SubtotalAmount { get; set; }

    public string? SubtotalCurrency { get; set; }

    public decimal? DiscountAmount { get; set; }

    public string? DiscountCurrency { get; set; }

    public decimal? TaxAmount { get; set; }

    public string? TaxCurrency { get; set; }

    public decimal? FreightAmount { get; set; }

    public string? FreightCurrency { get; set; }

    public decimal? OtherChargesAmount { get; set; }

    public string? OtherChargesCurrency { get; set; }

    public decimal? GrandTotalAmount { get; set; }

    public string? GrandTotalCurrency { get; set; }

    public string? Remarks { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// Current values of one line item (table <c>purchase_order_lines</c>). <see cref="LineIndex"/> is the extraction's
/// line index (<c>lineItems[i]</c> = <c>lineItemRows[i].index</c>), which links the line to its evidence.
/// </summary>
public sealed class PurchaseOrderLineEntity
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    public int LineIndex { get; set; }

    public string? LineNumber { get; set; }

    /// <summary>The customer's part number (mapped to an Epicor part by the future integration).</summary>
    public string? ItemCode { get; set; }

    public string? ItemRevision { get; set; }

    public string? SupplierItemCode { get; set; }

    public string? Description { get; set; }

    public decimal? Quantity { get; set; }

    public string? UnitOfMeasure { get; set; }

    public decimal? UnitPriceAmount { get; set; }

    public string? UnitPriceCurrency { get; set; }

    public decimal? PricingQuantity { get; set; }

    public decimal? DiscountAmount { get; set; }

    public string? DiscountCurrency { get; set; }

    public decimal? DiscountPercent { get; set; }

    public decimal? TaxRatePercent { get; set; }

    public decimal? TaxAmount { get; set; }

    public string? TaxCurrency { get; set; }

    public decimal? LineAmount { get; set; }

    public string? LineAmountCurrency { get; set; }

    public DateOnly? DeliveryDate { get; set; }

    /// <summary>JSON (jsonb) array of <c>LineItemReferenceDto</c>.</summary>
    public string References { get; set; } = "[]";

    /// <summary>JSON (jsonb) array of <c>PurchaseOrderReleaseDto</c>.</summary>
    public string Releases { get; set; } = "[]";

    public DateTimeOffset UpdatedAt { get; set; }
}
