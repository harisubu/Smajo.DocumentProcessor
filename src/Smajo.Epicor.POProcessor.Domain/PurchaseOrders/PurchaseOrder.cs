using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

/// <summary>The kind of purchase-order document, as far as it can be told from the document.</summary>
public enum PurchaseOrderDocumentType
{
    /// <summary>Not determined.</summary>
    Unknown = 0,

    /// <summary>A new (original) purchase order.</summary>
    PurchaseOrder = 1,

    /// <summary>A change or revision of an existing order.</summary>
    ChangeOrder = 2,

    /// <summary>A blanket / framework order.</summary>
    BlanketOrder = 3,

    /// <summary>A cancellation of an existing order.</summary>
    Cancellation = 4,

    /// <summary>
    /// A recognised business document that is <b>not</b> a purchase order (for example an invoice, delivery note,
    /// quotation or order confirmation). Distinct from <see cref="Unknown"/>, which means no document type could be
    /// determined (possibly a purchase order in an unrecognised format).
    /// </summary>
    Unsupported = 5,
}

/// <summary>
/// The canonical, customer-independent representation of a purchase order: business meaning, not document layout.
/// </summary>
/// <remarks>
/// Every value is optional: a purchase order is represented with whatever could be determined, and absence is
/// <see langword="null"/> (never an empty string or zero). Values here are the <b>resolved</b> values; how each one
/// was found is described by candidates, evidence and resolutions in <see cref="PurchaseOrderExtractionResult"/>.
/// The model performs no calculations and no business validation.
/// </remarks>
public sealed record PurchaseOrder
{
    public PurchaseOrder(PurchaseOrderHeader? header = null, IReadOnlyList<PurchaseOrderLineItem>? lineItems = null)
    {
        Header = header ?? new PurchaseOrderHeader();
        LineItems = lineItems?.ToList() ?? [];
        if (LineItems.Any(item => item is null))
        {
            throw new DomainException("Line items must not be null.");
        }
    }

    /// <summary>A purchase order about which nothing is known yet.</summary>
    public static PurchaseOrder Empty { get; } = new();

    public PurchaseOrderHeader Header { get; }

    /// <summary>Line items in document order. Index <c>i</c> is addressed as <c>lineItems[i]</c> in field paths.</summary>
    public IReadOnlyList<PurchaseOrderLineItem> LineItems { get; }
}

/// <summary>
/// Purchase-order header information. All fields are optional and typed; text values are trimmed and blank text is
/// rejected (use <see langword="null"/>).
/// </summary>
public sealed record PurchaseOrderHeader
{
    /// <summary>The buyer's purchase order number, as printed (identifiers are kept as text: leading zeros matter).</summary>
    public string? PurchaseOrderNumber { get; init => field = Text.Optional(value, nameof(PurchaseOrderNumber)); }

    public DateOnly? OrderDate { get; init; }

    /// <summary>Revision or change number, as printed.</summary>
    public string? RevisionNumber { get; init => field = Text.Optional(value, nameof(RevisionNumber)); }

    /// <summary>Track F: the date of the change or revision, as printed (for example "Revised: …" on a change order).</summary>
    public DateOnly? RevisionDate { get; init; }

    public PurchaseOrderDocumentType DocumentType { get; init; } = PurchaseOrderDocumentType.Unknown;

    /// <summary>Track F: the shipping method or carrier as printed ("Ship Via: Ground").</summary>
    public string? ShippingMethod { get; init => field = Text.Optional(value, nameof(ShippingMethod)); }

    /// <summary>Document currency, when stated for the whole order.</summary>
    public CurrencyCode? Currency { get; init; }

    /// <summary>The selling party (the PO is addressed to it).</summary>
    public Party? Supplier { get; init; }

    /// <summary>The ordering party (customer / buyer): the buying <b>organisation</b>.</summary>
    public Party? Buyer { get; init; }

    /// <summary>
    /// The buyer's contact person (purchasing agent), for example "Buyer: Jane Doe" on an ERP purchase order. Only
    /// <see cref="Party.Name"/>, <see cref="Party.Email"/> and <see cref="Party.Phone"/> are expected; it is never the
    /// buying organisation.
    /// </summary>
    public Party? BuyerContact { get; init; }

    public PostalAddress? BillToAddress { get; init; }

    public PostalAddress? ShipToAddress { get; init; }

    /// <summary>A separate delivery address, when the document distinguishes it from the ship-to address.</summary>
    public PostalAddress? DeliveryAddress { get; init; }

    /// <summary>Payment terms as printed (for example "30 days net").</summary>
    public string? PaymentTerms { get; init => field = Text.Optional(value, nameof(PaymentTerms)); }

    /// <summary>Delivery terms / Incoterms as printed (for example "DAP Hamburg").</summary>
    public string? DeliveryTerms { get; init => field = Text.Optional(value, nameof(DeliveryTerms)); }

    public DateOnly? RequestedDeliveryDate { get; init; }

    public DateOnly? ExpectedDeliveryDate { get; init; }

    public Money? Subtotal { get; init; }

    public Money? DiscountAmount { get; init; }

    public Money? TaxAmount { get; init; }

    public Money? FreightAmount { get; init; }

    public Money? OtherCharges { get; init; }

    public Money? GrandTotal { get; init; }

    /// <summary>Remarks or notes as printed.</summary>
    public string? Remarks { get; init => field = Text.Optional(value, nameof(Remarks)); }
}

/// <summary>A purchase-order line. All fields are optional; no amounts are derived or recalculated.</summary>
public sealed record PurchaseOrderLineItem
{
    /// <summary>Line or position number as printed ("10", "10.1", "A").</summary>
    public string? LineNumber { get; init => field = Text.Optional(value, nameof(LineNumber)); }

    /// <summary>The buyer's item or product code (for example the Epicor part number).</summary>
    public string? ItemCode { get; init => field = Text.Optional(value, nameof(ItemCode)); }

    /// <summary>The revision of the item, as printed (for example the Epicor part revision).</summary>
    public string? ItemRevision { get; init => field = Text.Optional(value, nameof(ItemRevision)); }

    /// <summary>The supplier's item code.</summary>
    public string? SupplierItemCode { get; init => field = Text.Optional(value, nameof(SupplierItemCode)); }

    public string? Description { get; init => field = Text.Optional(value, nameof(Description)); }

    /// <summary>Ordered quantity (decimal: fractional quantities and any scale are allowed).</summary>
    public decimal? Quantity { get; init; }

    /// <summary>Unit of measure as printed ("PCS", "kg", "EA").</summary>
    public string? UnitOfMeasure { get; init => field = Text.Optional(value, nameof(UnitOfMeasure)); }

    /// <summary>
    /// The price per <see cref="PricingQuantity"/> units, as printed ("45.00/100" is 45.00 per 100 units). Never
    /// converted to a price per unit.
    /// </summary>
    public Money? UnitPrice { get; init; }

    /// <summary>
    /// The quantity the unit price refers to, when printed with it ("45.00/1" → 1, "45.00/100" → 100); null when the
    /// document prints no pricing quantity (it is not assumed to be 1).
    /// </summary>
    public decimal? PricingQuantity { get; init; }

    public Money? DiscountAmount { get; init; }

    /// <summary>Discount in percent as printed (for example 2.5 for 2.5 %).</summary>
    public decimal? DiscountPercent { get; init; }

    /// <summary>Tax rate in percent as printed (for example 19 for 19 %).</summary>
    public decimal? TaxRatePercent { get; init; }

    public Money? TaxAmount { get; init; }

    public Money? LineAmount { get; init; }

    public DateOnly? DeliveryDate { get; init; }

    /// <summary>
    /// Track F: the line's release (delivery) schedule in document order, as printed; empty when the document prints
    /// none. Index <c>j</c> is addressed as <c>lineItems[i].releases[j]</c>. Release quantities are never ordered
    /// quantities, and <see cref="DeliveryDate"/> is still derived only by its own rules.
    /// </summary>
    public IReadOnlyList<PurchaseOrderRelease> Releases
    {
        get;
        init => field = value?.ToList() ?? throw new DomainException("Releases must not be null; use an empty list.");
    } = [];

    /// <summary>Additional reference fields (for example a project or drawing number), as name/value pairs.</summary>
    public IReadOnlyList<LineItemReference> References
    {
        get;
        init => field = value?.ToList() ?? throw new DomainException("References must not be null; use an empty list.");
    } = [];
}

/// <summary>
/// Track F: one scheduled release (delivery) of a line item. All fields are optional and kept as printed; nothing is
/// derived (an undated release has no due date, a missing release number is not invented).
/// </summary>
public sealed record PurchaseOrderRelease
{
    /// <summary>The release number as printed ("1", "2").</summary>
    public string? ReleaseNumber { get; init => field = Text.Optional(value, nameof(ReleaseNumber)); }

    public DateOnly? DueDate { get; init; }

    /// <summary>The release quantity (part of the line's ordered quantity).</summary>
    public decimal? Quantity { get; init; }

    public string? UnitOfMeasure { get; init => field = Text.Optional(value, nameof(UnitOfMeasure)); }

    /// <summary>A status printed for the release, for example "Closed" (already fulfilled); null when none is printed.</summary>
    public string? Status { get; init => field = Text.Optional(value, nameof(Status)); }
}

/// <summary>A named reference on a line item; the name is the document's own label, kept as printed.</summary>
public sealed record LineItemReference
{
    public LineItemReference(string name, string value)
    {
        Name = Text.Required(name, nameof(name));
        Value = Text.Required(value, nameof(value));
    }

    public string Name { get; }

    public string Value { get; }
}
