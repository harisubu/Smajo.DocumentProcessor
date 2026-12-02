using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;

/// <summary>What a line-item table column holds, as stated by its header (no values are interpreted in Phase 6b).</summary>
internal enum TableColumnKind
{
    LineNumber,
    ItemCode,

    /// <summary>
    /// "Item", "Item No", "Item Number": the item code on some forms, the line (position) number on others. Resolved
    /// from the other columns of the header (<see cref="LineItemColumnLabels.ResolveItem"/>); when the header gives no
    /// evidence it stays ambiguous and no field is taken from it.
    /// </summary>
    Item,

    Revision,
    Description,
    SupplierItemCode,
    Quantity,
    UnitOfMeasure,
    UnitPrice,
    DiscountPercent,
    DiscountAmount,
    TaxRate,
    TaxAmount,
    LineAmount,
    DeliveryDate,

    /// <summary>A currency column of the line ("Currency", "Curr"): the code printed in the line's own cell.</summary>
    Currency,

    /// <summary>Release (delivery schedule) sub-table: the release number ("Rel").</summary>
    ReleaseNumber,

    /// <summary>Release sub-table: the due date.</summary>
    ReleaseDueDate,

    /// <summary>Release sub-table: the release quantity.</summary>
    ReleaseQuantity,

    /// <summary>Release sub-table: the tax (taxable) column.</summary>
    ReleaseTax,
}

/// <summary>
/// The generic, customer-independent English column-header vocabulary of line-item tables and of release
/// (delivery-schedule) sub-tables. Maintained centrally like <c>HeaderLabels</c>; customer-specific headers and other
/// languages belong to extraction profiles (Phase 7).
/// </summary>
/// <remarks>
/// Phrases are matched on normalised tokens (lower case, ':' and '.' removed), left to right, longest phrase first,
/// so "Unit Price" is never read as "Unit" (unit of measure) and "Order Qty" never as two columns.
/// </remarks>
internal static class LineItemColumnLabels
{
    public static ColumnVocabulary Main { get; } = new(
    [
        (TableColumnKind.LineNumber, "Line"), (TableColumnKind.LineNumber, "Line No"), (TableColumnKind.LineNumber, "Line Number"),
        (TableColumnKind.LineNumber, "Ln"), (TableColumnKind.LineNumber, "Pos"), (TableColumnKind.LineNumber, "Position"),

        (TableColumnKind.ItemCode, "Part Number"), (TableColumnKind.ItemCode, "Part No"), (TableColumnKind.ItemCode, "Part #"),
        (TableColumnKind.ItemCode, "Part"), (TableColumnKind.ItemCode, "Item Code"), (TableColumnKind.Item, "Item Number"),
        (TableColumnKind.Item, "Item No"), (TableColumnKind.Item, "Item #"), (TableColumnKind.Item, "Item"), (TableColumnKind.ItemCode, "Material"),
        (TableColumnKind.ItemCode, "Material No"), (TableColumnKind.ItemCode, "Article"), (TableColumnKind.ItemCode, "Article No"),
        (TableColumnKind.ItemCode, "Product Code"), (TableColumnKind.ItemCode, "Product"), (TableColumnKind.ItemCode, "SKU"),

        (TableColumnKind.SupplierItemCode, "Supplier Part"), (TableColumnKind.SupplierItemCode, "Supplier Part No"),
        (TableColumnKind.SupplierItemCode, "Vendor Part"), (TableColumnKind.SupplierItemCode, "Vendor Part No"),
        (TableColumnKind.SupplierItemCode, "Supplier Item"), (TableColumnKind.SupplierItemCode, "Vendor Item"),

        (TableColumnKind.Revision, "Rev"), (TableColumnKind.Revision, "Revision"), (TableColumnKind.Revision, "Rev No"),

        (TableColumnKind.Description, "Description"), (TableColumnKind.Description, "Item Description"),
        (TableColumnKind.Description, "Material Description"), (TableColumnKind.Description, "Product Description"),
        (TableColumnKind.Description, "Article Description"), (TableColumnKind.Description, "Desc"),

        (TableColumnKind.Quantity, "Qty"), (TableColumnKind.Quantity, "Quantity"), (TableColumnKind.Quantity, "Order Qty"),
        (TableColumnKind.Quantity, "Ordered Qty"), (TableColumnKind.Quantity, "Qty Ordered"), (TableColumnKind.Quantity, "Order Quantity"),
        (TableColumnKind.Quantity, "Ordered Quantity"),

        (TableColumnKind.UnitOfMeasure, "UOM"), (TableColumnKind.UnitOfMeasure, "Unit of Measure"), (TableColumnKind.UnitOfMeasure, "Unit"),
        (TableColumnKind.UnitOfMeasure, "Units"),

        (TableColumnKind.UnitPrice, "Unit Price"), (TableColumnKind.UnitPrice, "Price"), (TableColumnKind.UnitPrice, "Unit Cost"),
        (TableColumnKind.UnitPrice, "Price per Unit"), (TableColumnKind.UnitPrice, "Net Price"), (TableColumnKind.UnitPrice, "Rate"),

        (TableColumnKind.DiscountPercent, "Disc %"), (TableColumnKind.DiscountPercent, "Discount %"), (TableColumnKind.DiscountPercent, "Disc%"),
        (TableColumnKind.DiscountPercent, "Discount%"),
        (TableColumnKind.DiscountAmount, "Discount"), (TableColumnKind.DiscountAmount, "Disc"), (TableColumnKind.DiscountAmount, "Discount Amount"),

        (TableColumnKind.TaxRate, "Tax %"), (TableColumnKind.TaxRate, "VAT %"), (TableColumnKind.TaxRate, "GST %"), (TableColumnKind.TaxRate, "Tax%"),
        (TableColumnKind.TaxRate, "VAT%"), (TableColumnKind.TaxRate, "Tax Rate"), (TableColumnKind.TaxRate, "VAT Rate"),
        (TableColumnKind.TaxAmount, "Tax Amount"), (TableColumnKind.TaxAmount, "VAT Amount"), (TableColumnKind.TaxAmount, "Tax"),
        (TableColumnKind.TaxAmount, "VAT"), (TableColumnKind.TaxAmount, "GST"),

        (TableColumnKind.LineAmount, "Ext Price"), (TableColumnKind.LineAmount, "Extended Price"), (TableColumnKind.LineAmount, "Ext Amount"),
        (TableColumnKind.LineAmount, "Extended Amount"), (TableColumnKind.LineAmount, "Amount"), (TableColumnKind.LineAmount, "Line Total"),
        (TableColumnKind.LineAmount, "Line Amount"), (TableColumnKind.LineAmount, "Total"), (TableColumnKind.LineAmount, "Total Price"),
        (TableColumnKind.LineAmount, "Net Amount"), (TableColumnKind.LineAmount, "Net Value"), (TableColumnKind.LineAmount, "Value"),

        (TableColumnKind.DeliveryDate, "Due Date"), (TableColumnKind.DeliveryDate, "Delivery Date"), (TableColumnKind.DeliveryDate, "Need By"),
        (TableColumnKind.DeliveryDate, "Need By Date"), (TableColumnKind.DeliveryDate, "Required Date"), (TableColumnKind.DeliveryDate, "Requested Date"),
        (TableColumnKind.DeliveryDate, "Date"),

        (TableColumnKind.Currency, "Currency"), (TableColumnKind.Currency, "Curr"),
    ]);

    public static ColumnVocabulary Release { get; } = new(
    [
        (TableColumnKind.ReleaseNumber, "Rel"), (TableColumnKind.ReleaseNumber, "Release"), (TableColumnKind.ReleaseNumber, "Rel No"),
        (TableColumnKind.ReleaseNumber, "Release No"),
        (TableColumnKind.ReleaseDueDate, "Due Date"), (TableColumnKind.ReleaseDueDate, "Delivery Date"), (TableColumnKind.ReleaseDueDate, "Date"),
        (TableColumnKind.ReleaseQuantity, "Quantity"), (TableColumnKind.ReleaseQuantity, "Qty"), (TableColumnKind.ReleaseQuantity, "Release Qty"),
        (TableColumnKind.ReleaseTax, "Tax"), (TableColumnKind.ReleaseTax, "Taxable"),
    ]);

    /// <summary>Kinds that identify the item of a row; a main header needs at least one.</summary>
    public static bool IsIdentifying(TableColumnKind kind) =>
        kind is TableColumnKind.LineNumber or TableColumnKind.ItemCode or TableColumnKind.Item or TableColumnKind.Description;

    /// <summary>
    /// Resolves an "Item" column from the header's other columns: with an explicit line-number column and no explicit
    /// item column it is the item code ("Pos | Item | Description"); with an explicit item column and no line-number
    /// column it is the line number ("Item | Material | Description"); otherwise it stays <see cref="TableColumnKind.Item"/>.
    /// </summary>
    public static TableColumnKind ResolveItem(IEnumerable<IReadOnlyList<TableColumnKind>> headerKinds)
    {
        var kinds = headerKinds.SelectMany(column => column).ToList();
        var lineNumber = kinds.Contains(TableColumnKind.LineNumber);
        var itemCode = kinds.Contains(TableColumnKind.ItemCode);
        return (lineNumber, itemCode) switch
        {
            (true, false) => TableColumnKind.ItemCode,
            (false, true) => TableColumnKind.LineNumber,
            _ => TableColumnKind.Item,
        };
    }

    /// <summary>Kinds that hold quantities or amounts; a main header needs at least one.</summary>
    public static bool IsQuantityOrAmount(TableColumnKind kind) =>
        kind is TableColumnKind.Quantity or TableColumnKind.UnitPrice or TableColumnKind.LineAmount;
}

/// <summary>A phrase vocabulary matched longest phrase first over normalised header tokens.</summary>
internal sealed class ColumnVocabulary
{
    private readonly (TableColumnKind Kind, string[] Tokens)[] _phrases;

    public ColumnVocabulary(IEnumerable<(TableColumnKind Kind, string Phrase)> phrases)
    {
        _phrases = phrases
            .Select(entry => (entry.Kind, Tokens: entry.Phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(HeaderLayout.Normalize).ToArray()))
            .OrderByDescending(entry => entry.Tokens.Length)
            .ThenByDescending(entry => entry.Tokens.Sum(token => token.Length))
            .ToArray();
    }

    /// <summary>
    /// Phrases found in <paramref name="tokens"/>, left to right without overlaps; tokens not covered are counted. A
    /// phrase never spans tokens of different <paramref name="groups"/> (words separated by a wide gap are separate
    /// headers, so "Item" and "Description" far apart are not read as "Item Description").
    /// </summary>
    public IReadOnlyList<(TableColumnKind Kind, int Start, int End)> Match(IReadOnlyList<string> tokens, IReadOnlyList<int> groups, out int unmatched)
    {
        var matches = new List<(TableColumnKind, int, int)>();
        unmatched = 0;
        var index = 0;
        while (index < tokens.Count)
        {
            var found = false;
            foreach (var (kind, phrase) in _phrases)
            {
                if (index + phrase.Length <= tokens.Count
                    && groups[index + phrase.Length - 1] == groups[index]
                    && phrase.Select((token, offset) => tokens[index + offset] == token).All(equal => equal))
                {
                    matches.Add((kind, index, index + phrase.Length));
                    index += phrase.Length;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                unmatched++;
                index++;
            }
        }

        return matches;
    }
}
