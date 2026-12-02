using System.Globalization;
using System.Text.RegularExpressions;
using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

/// <summary>The type of value a purchase-order field holds.</summary>
public enum FieldValueKind
{
    Text = 1,
    Date = 2,
    Decimal = 3,
    Money = 4,
    Currency = 5,
    Address = 6,
    DocumentType = 7,
}

/// <summary>
/// An interpreted (typed) field value: exactly one of the typed members is set, according to <see cref="Kind"/>.
/// </summary>
public sealed record FieldValue
{
    private FieldValue(FieldValueKind kind)
    {
        Kind = kind;
    }

    public FieldValueKind Kind { get; }

    public string? Text { get; private init; }

    public DateOnly? Date { get; private init; }

    public decimal? Decimal { get; private init; }

    public Money? Money { get; private init; }

    public CurrencyCode? Currency { get; private init; }

    public PostalAddress? Address { get; private init; }

    public PurchaseOrderDocumentType? DocumentType { get; private init; }

    public static FieldValue FromText(string text) => new(FieldValueKind.Text) { Text = PurchaseOrders.Text.Required(text, nameof(text)) };

    public static FieldValue FromDate(DateOnly date) => new(FieldValueKind.Date) { Date = date };

    public static FieldValue FromDecimal(decimal value) => new(FieldValueKind.Decimal) { Decimal = value };

    public static FieldValue FromMoney(Money money) => new(FieldValueKind.Money) { Money = money ?? throw new ArgumentNullException(nameof(money)) };

    public static FieldValue FromCurrency(CurrencyCode currency) => new(FieldValueKind.Currency) { Currency = currency ?? throw new ArgumentNullException(nameof(currency)) };

    public static FieldValue FromAddress(PostalAddress address) => new(FieldValueKind.Address) { Address = address ?? throw new ArgumentNullException(nameof(address)) };

    /// <summary>A value of <paramref name="kind"/> without content; only used to clear a field (<see cref="PurchaseOrderFieldCatalog.ClearValue"/>).</summary>
    internal static FieldValue Empty(FieldValueKind kind) => new(kind);

    public static FieldValue FromDocumentType(PurchaseOrderDocumentType type) =>
        Enum.IsDefined(type) ? new(FieldValueKind.DocumentType) { DocumentType = type } : throw new DomainException("Unknown document type.");

    public override string ToString() => Kind switch
    {
        FieldValueKind.Text => Text!,
        FieldValueKind.Date => Date!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        FieldValueKind.Decimal => Decimal!.Value.ToString(CultureInfo.InvariantCulture),
        FieldValueKind.Money => Money!.ToString(),
        FieldValueKind.Currency => Currency!.Value,
        FieldValueKind.Address => Address!.OriginalText ?? string.Join(", ", Address.Lines),
        _ => DocumentType!.Value.ToString(),
    };
}

/// <summary>
/// Addresses one canonical purchase-order field, for example <c>header.purchaseOrderNumber</c>, <c>supplier.name</c>
/// or <c>lineItems[0].quantity</c> (zero-based line index). Only paths known to <see cref="PurchaseOrderFieldCatalog"/>
/// can be created, so candidates and evidence can never refer to a non-existent field.
/// </summary>
public sealed partial record FieldPath
{
    private FieldPath(string value, string property, int? lineIndex, FieldValueKind kind, int? releaseIndex = null)
    {
        Value = value;
        Property = property;
        LineIndex = lineIndex;
        Kind = kind;
        ReleaseIndex = releaseIndex;
    }

    /// <summary>Track F: zero-based release index within the line (<c>lineItems[i].releases[j].…</c>), otherwise null.</summary>
    public int? ReleaseIndex { get; }

    /// <summary>The path text, for example <c>lineItems[2].unitPrice</c>.</summary>
    public string Value { get; }

    /// <summary>The path without the line index, for example <c>lineItems.unitPrice</c>.</summary>
    public string Property { get; }

    /// <summary>Zero-based line-item index, or null for header and party fields.</summary>
    public int? LineIndex { get; }

    /// <summary>The value kind the field holds.</summary>
    public FieldValueKind Kind { get; }

    /// <exception cref="DomainException">The path is not a known purchase-order field.</exception>
    public static FieldPath Parse(string path) =>
        TryParse(path, out var fieldPath) ? fieldPath : throw new DomainException($"'{path}' is not a known purchase-order field.");

    public static bool TryParse(string? path, out FieldPath fieldPath)
    {
        fieldPath = null!;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var match = LineItemPattern().Match(path);
        if (match.Success)
        {
            var release = match.Groups["release"];
            var property = (release.Success ? "lineItems.releases." : "lineItems.") + match.Groups["property"].Value;
            if (!int.TryParse(match.Groups["index"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                || !PurchaseOrderFieldCatalog.TryGetKind(property, out var lineKind))
            {
                return false;
            }

            int? releaseIndex = release.Success ? int.Parse(release.Value, NumberStyles.None, CultureInfo.InvariantCulture) : null;
            fieldPath = new FieldPath(path, property, index, lineKind, releaseIndex);
            return true;
        }

        if (path.Contains('[', StringComparison.Ordinal) || path.StartsWith("lineItems.", StringComparison.Ordinal)
            || !PurchaseOrderFieldCatalog.TryGetKind(path, out var kind))
        {
            return false;
        }

        fieldPath = new FieldPath(path, path, null, kind);
        return true;
    }

    /// <summary>The path of a line-item field, for example <c>LineItem(0, "quantity")</c>.</summary>
    public static FieldPath LineItem(int index, string property)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        return Parse(string.Create(CultureInfo.InvariantCulture, $"lineItems[{index}].{property}"));
    }

    /// <summary>Track F: the path of a release field, for example <c>Release(0, 1, "dueDate")</c> → <c>lineItems[0].releases[1].dueDate</c>.</summary>
    public static FieldPath Release(int index, int release, string property)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(release);
        return Parse(string.Create(CultureInfo.InvariantCulture, $"lineItems[{index}].releases[{release}].{property}"));
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^lineItems\[(?<index>0|[1-9][0-9]{0,5})\](?:\.releases\[(?<release>0|[1-9][0-9]{0,3})\])?\.(?<property>[a-z][A-Za-z]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex LineItemPattern();
}

/// <summary>Well-known paths of header and party fields.</summary>
public static class PurchaseOrderFields
{
    public static FieldPath PurchaseOrderNumber { get; } = FieldPath.Parse("header.purchaseOrderNumber");
    public static FieldPath OrderDate { get; } = FieldPath.Parse("header.orderDate");
    public static FieldPath RevisionNumber { get; } = FieldPath.Parse("header.revisionNumber");
    public static FieldPath RevisionDate { get; } = FieldPath.Parse("header.revisionDate");
    public static FieldPath ShippingMethod { get; } = FieldPath.Parse("header.shippingMethod");
    public static FieldPath DocumentType { get; } = FieldPath.Parse("header.documentType");
    public static FieldPath Currency { get; } = FieldPath.Parse("header.currency");
    public static FieldPath BillToAddress { get; } = FieldPath.Parse("header.billToAddress");
    public static FieldPath ShipToAddress { get; } = FieldPath.Parse("header.shipToAddress");
    public static FieldPath DeliveryAddress { get; } = FieldPath.Parse("header.deliveryAddress");
    public static FieldPath PaymentTerms { get; } = FieldPath.Parse("header.paymentTerms");
    public static FieldPath DeliveryTerms { get; } = FieldPath.Parse("header.deliveryTerms");
    public static FieldPath RequestedDeliveryDate { get; } = FieldPath.Parse("header.requestedDeliveryDate");
    public static FieldPath ExpectedDeliveryDate { get; } = FieldPath.Parse("header.expectedDeliveryDate");
    public static FieldPath Subtotal { get; } = FieldPath.Parse("header.subtotal");
    public static FieldPath DiscountAmount { get; } = FieldPath.Parse("header.discountAmount");
    public static FieldPath TaxAmount { get; } = FieldPath.Parse("header.taxAmount");
    public static FieldPath FreightAmount { get; } = FieldPath.Parse("header.freightAmount");
    public static FieldPath OtherCharges { get; } = FieldPath.Parse("header.otherCharges");
    public static FieldPath GrandTotal { get; } = FieldPath.Parse("header.grandTotal");
    public static FieldPath Remarks { get; } = FieldPath.Parse("header.remarks");
    public static FieldPath SupplierName { get; } = FieldPath.Parse("supplier.name");
    public static FieldPath BuyerName { get; } = FieldPath.Parse("buyer.name");
    public static FieldPath BuyerContactName { get; } = FieldPath.Parse("buyerContact.name");
}

/// <summary>
/// The catalogue of canonical fields: value kind, how to read the resolved value from a <see cref="PurchaseOrder"/> and
/// how to apply a selected value to it. This is the single place that maps field paths to the model.
/// </summary>
public static class PurchaseOrderFieldCatalog
{
    private static readonly Dictionary<string, Definition> Definitions = Build();

    /// <summary>All field properties (line-item fields as <c>lineItems.&lt;property&gt;</c>).</summary>
    public static IReadOnlyCollection<string> Properties => Definitions.Keys;

    internal static bool TryGetKind(string property, out FieldValueKind kind)
    {
        var found = Definitions.TryGetValue(property, out var definition);
        kind = found ? definition!.Kind : default;
        return found;
    }

    /// <summary>The resolved value of <paramref name="field"/>, or null when absent.</summary>
    public static FieldValue? GetValue(PurchaseOrder purchaseOrder, FieldPath field)
    {
        ArgumentNullException.ThrowIfNull(purchaseOrder);
        ArgumentNullException.ThrowIfNull(field);

        var definition = Definitions[field.Property];
        if (field.LineIndex is { } index && field.ReleaseIndex is { } release)
        {
            return index < purchaseOrder.LineItems.Count && release < purchaseOrder.LineItems[index].Releases.Count
                ? definition.GetRelease!(purchaseOrder.LineItems[index].Releases[release])
                : null;
        }

        if (field.LineIndex is { } lineIndex)
        {
            return lineIndex < purchaseOrder.LineItems.Count ? definition.GetLine!(purchaseOrder.LineItems[lineIndex]) : null;
        }

        return definition.GetHeader!(purchaseOrder);
    }

    /// <summary>
    /// Returns a copy of <paramref name="purchaseOrder"/> with <paramref name="field"/> set to <paramref name="value"/>.
    /// Line items are appended as empty items when the index is beyond the current list.
    /// </summary>
    /// <exception cref="DomainException">The value kind does not match the field.</exception>
    public static PurchaseOrder SetValue(PurchaseOrder purchaseOrder, FieldPath field, FieldValue value)
    {
        ArgumentNullException.ThrowIfNull(purchaseOrder);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Kind != field.Kind)
        {
            throw new DomainException($"Field '{field}' holds {field.Kind} values, not {value.Kind}.");
        }

        var definition = Definitions[field.Property];
        if (field.LineIndex is not { } index)
        {
            return definition.SetHeader!(purchaseOrder, value);
        }

        var lines = purchaseOrder.LineItems.ToList();
        while (lines.Count <= index)
        {
            lines.Add(new PurchaseOrderLineItem());
        }

        if (field.ReleaseIndex is { } release)
        {
            var releases = lines[index].Releases.ToList();
            while (releases.Count <= release)
            {
                releases.Add(new PurchaseOrderRelease());
            }

            releases[release] = definition.SetRelease!(releases[release], value);
            lines[index] = lines[index] with { Releases = releases };
        }
        else
        {
            lines[index] = definition.SetLine!(lines[index], value);
        }

        return new PurchaseOrder(purchaseOrder.Header, lines);
    }

    /// <summary>
    /// Returns a copy of <paramref name="purchaseOrder"/> with <paramref name="field"/> removed (no value). The document
    /// type is reset to <see cref="PurchaseOrderDocumentType.Unknown"/>.
    /// </summary>
    public static PurchaseOrder ClearValue(PurchaseOrder purchaseOrder, FieldPath field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Kind == FieldValueKind.DocumentType
            ? SetValue(purchaseOrder, field, FieldValue.FromDocumentType(PurchaseOrderDocumentType.Unknown))
            : SetValue(purchaseOrder, field, FieldValue.Empty(field.Kind));
    }

    private static Dictionary<string, Definition> Build()
    {
        var map = new Dictionary<string, Definition>(StringComparer.Ordinal);

        void HeaderField(string name, FieldValueKind kind, Func<PurchaseOrderHeader, FieldValue?> get, Func<PurchaseOrderHeader, FieldValue, PurchaseOrderHeader> set) =>
            map.Add("header." + name, new Definition(kind, po => get(po.Header), (po, value) => new PurchaseOrder(set(po.Header, value), po.LineItems), null, null));

        void PartyFields(string role, Func<PurchaseOrderHeader, Party?> getParty, Func<PurchaseOrderHeader, Party, PurchaseOrderHeader> setParty)
        {
            void Field(string name, FieldValueKind kind, Func<Party, FieldValue?> get, Func<Party, FieldValue, Party> set) =>
                map.Add(
                    $"{role}.{name}",
                    new Definition(
                        kind,
                        po => getParty(po.Header) is { } party ? get(party) : null,
                        (po, value) => new PurchaseOrder(setParty(po.Header, set(getParty(po.Header) ?? Party.Empty, value)), po.LineItems),
                        null,
                        null));

            Field("name", FieldValueKind.Text, party => Text(party.Name), (party, value) => party with { Name = value.Text });
            Field("address", FieldValueKind.Address, party => Address(party.Address), (party, value) => party with { Address = value.Address });
            Field("taxRegistrationId", FieldValueKind.Text, party => Text(party.TaxRegistrationId), (party, value) => party with { TaxRegistrationId = value.Text });
            Field("email", FieldValueKind.Text, party => Text(party.Email), (party, value) => party with { Email = value.Text });
            Field("phone", FieldValueKind.Text, party => Text(party.Phone), (party, value) => party with { Phone = value.Text });
            Field("externalId", FieldValueKind.Text, party => Text(party.ExternalId), (party, value) => party with { ExternalId = value.Text });
        }

        void LineField(string name, FieldValueKind kind, Func<PurchaseOrderLineItem, FieldValue?> get, Func<PurchaseOrderLineItem, FieldValue, PurchaseOrderLineItem> set) =>
            map.Add("lineItems." + name, new Definition(kind, null, null, get, set));

        void ReleaseField(string name, FieldValueKind kind, Func<PurchaseOrderRelease, FieldValue?> get, Func<PurchaseOrderRelease, FieldValue, PurchaseOrderRelease> set) =>
            map.Add("lineItems.releases." + name, new Definition(kind, null, null, null, null, get, set));

        HeaderField("purchaseOrderNumber", FieldValueKind.Text, h => Text(h.PurchaseOrderNumber), (h, v) => h with { PurchaseOrderNumber = v.Text });
        HeaderField("orderDate", FieldValueKind.Date, h => Date(h.OrderDate), (h, v) => h with { OrderDate = v.Date });
        HeaderField("revisionNumber", FieldValueKind.Text, h => Text(h.RevisionNumber), (h, v) => h with { RevisionNumber = v.Text });
        HeaderField("revisionDate", FieldValueKind.Date, h => Date(h.RevisionDate), (h, v) => h with { RevisionDate = v.Date });
        HeaderField("shippingMethod", FieldValueKind.Text, h => Text(h.ShippingMethod), (h, v) => h with { ShippingMethod = v.Text });
        HeaderField("documentType", FieldValueKind.DocumentType, h => h.DocumentType == PurchaseOrderDocumentType.Unknown ? null : FieldValue.FromDocumentType(h.DocumentType), (h, v) => h with { DocumentType = v.DocumentType!.Value });
        HeaderField("currency", FieldValueKind.Currency, h => h.Currency is null ? null : FieldValue.FromCurrency(h.Currency), (h, v) => h with { Currency = v.Currency });
        HeaderField("billToAddress", FieldValueKind.Address, h => Address(h.BillToAddress), (h, v) => h with { BillToAddress = v.Address });
        HeaderField("shipToAddress", FieldValueKind.Address, h => Address(h.ShipToAddress), (h, v) => h with { ShipToAddress = v.Address });
        HeaderField("deliveryAddress", FieldValueKind.Address, h => Address(h.DeliveryAddress), (h, v) => h with { DeliveryAddress = v.Address });
        HeaderField("paymentTerms", FieldValueKind.Text, h => Text(h.PaymentTerms), (h, v) => h with { PaymentTerms = v.Text });
        HeaderField("deliveryTerms", FieldValueKind.Text, h => Text(h.DeliveryTerms), (h, v) => h with { DeliveryTerms = v.Text });
        HeaderField("requestedDeliveryDate", FieldValueKind.Date, h => Date(h.RequestedDeliveryDate), (h, v) => h with { RequestedDeliveryDate = v.Date });
        HeaderField("expectedDeliveryDate", FieldValueKind.Date, h => Date(h.ExpectedDeliveryDate), (h, v) => h with { ExpectedDeliveryDate = v.Date });
        HeaderField("subtotal", FieldValueKind.Money, h => MoneyValue(h.Subtotal), (h, v) => h with { Subtotal = v.Money });
        HeaderField("discountAmount", FieldValueKind.Money, h => MoneyValue(h.DiscountAmount), (h, v) => h with { DiscountAmount = v.Money });
        HeaderField("taxAmount", FieldValueKind.Money, h => MoneyValue(h.TaxAmount), (h, v) => h with { TaxAmount = v.Money });
        HeaderField("freightAmount", FieldValueKind.Money, h => MoneyValue(h.FreightAmount), (h, v) => h with { FreightAmount = v.Money });
        HeaderField("otherCharges", FieldValueKind.Money, h => MoneyValue(h.OtherCharges), (h, v) => h with { OtherCharges = v.Money });
        HeaderField("grandTotal", FieldValueKind.Money, h => MoneyValue(h.GrandTotal), (h, v) => h with { GrandTotal = v.Money });
        HeaderField("remarks", FieldValueKind.Text, h => Text(h.Remarks), (h, v) => h with { Remarks = v.Text });

        PartyFields("supplier", h => h.Supplier, (h, party) => h with { Supplier = party });
        PartyFields("buyer", h => h.Buyer, (h, party) => h with { Buyer = party });
        PartyFields("buyerContact", h => h.BuyerContact, (h, party) => h with { BuyerContact = party });

        LineField("lineNumber", FieldValueKind.Text, l => Text(l.LineNumber), (l, v) => l with { LineNumber = v.Text });
        LineField("itemCode", FieldValueKind.Text, l => Text(l.ItemCode), (l, v) => l with { ItemCode = v.Text });
        LineField("itemRevision", FieldValueKind.Text, l => Text(l.ItemRevision), (l, v) => l with { ItemRevision = v.Text });
        LineField("supplierItemCode", FieldValueKind.Text, l => Text(l.SupplierItemCode), (l, v) => l with { SupplierItemCode = v.Text });
        LineField("description", FieldValueKind.Text, l => Text(l.Description), (l, v) => l with { Description = v.Text });
        LineField("quantity", FieldValueKind.Decimal, l => DecimalValue(l.Quantity), (l, v) => l with { Quantity = v.Decimal });
        LineField("unitOfMeasure", FieldValueKind.Text, l => Text(l.UnitOfMeasure), (l, v) => l with { UnitOfMeasure = v.Text });
        LineField("unitPrice", FieldValueKind.Money, l => MoneyValue(l.UnitPrice), (l, v) => l with { UnitPrice = v.Money });
        LineField("pricingQuantity", FieldValueKind.Decimal, l => DecimalValue(l.PricingQuantity), (l, v) => l with { PricingQuantity = v.Decimal });
        LineField("discountAmount", FieldValueKind.Money, l => MoneyValue(l.DiscountAmount), (l, v) => l with { DiscountAmount = v.Money });
        LineField("discountPercent", FieldValueKind.Decimal, l => DecimalValue(l.DiscountPercent), (l, v) => l with { DiscountPercent = v.Decimal });
        LineField("taxRatePercent", FieldValueKind.Decimal, l => DecimalValue(l.TaxRatePercent), (l, v) => l with { TaxRatePercent = v.Decimal });
        LineField("taxAmount", FieldValueKind.Money, l => MoneyValue(l.TaxAmount), (l, v) => l with { TaxAmount = v.Money });
        LineField("lineAmount", FieldValueKind.Money, l => MoneyValue(l.LineAmount), (l, v) => l with { LineAmount = v.Money });
        LineField("deliveryDate", FieldValueKind.Date, l => Date(l.DeliveryDate), (l, v) => l with { DeliveryDate = v.Date });

        ReleaseField("releaseNumber", FieldValueKind.Text, r => Text(r.ReleaseNumber), (r, v) => r with { ReleaseNumber = v.Text });
        ReleaseField("dueDate", FieldValueKind.Date, r => Date(r.DueDate), (r, v) => r with { DueDate = v.Date });
        ReleaseField("quantity", FieldValueKind.Decimal, r => DecimalValue(r.Quantity), (r, v) => r with { Quantity = v.Decimal });
        ReleaseField("unitOfMeasure", FieldValueKind.Text, r => Text(r.UnitOfMeasure), (r, v) => r with { UnitOfMeasure = v.Text });
        ReleaseField("status", FieldValueKind.Text, r => Text(r.Status), (r, v) => r with { Status = v.Text });

        return map;
    }

    private static FieldValue? Text(string? value) => value is null ? null : FieldValue.FromText(value);

    private static FieldValue? Date(DateOnly? value) => value is { } date ? FieldValue.FromDate(date) : null;

    private static FieldValue? DecimalValue(decimal? value) => value is { } number ? FieldValue.FromDecimal(number) : null;

    private static FieldValue? MoneyValue(Money? value) => value is null ? null : FieldValue.FromMoney(value);

    private static FieldValue? Address(PostalAddress? value) => value is null ? null : FieldValue.FromAddress(value);

    private sealed record Definition(
        FieldValueKind Kind,
        Func<PurchaseOrder, FieldValue?>? GetHeader,
        Func<PurchaseOrder, FieldValue, PurchaseOrder>? SetHeader,
        Func<PurchaseOrderLineItem, FieldValue?>? GetLine,
        Func<PurchaseOrderLineItem, FieldValue, PurchaseOrderLineItem>? SetLine,
        Func<PurchaseOrderRelease, FieldValue?>? GetRelease = null,
        Func<PurchaseOrderRelease, FieldValue, PurchaseOrderRelease>? SetRelease = null);
}
