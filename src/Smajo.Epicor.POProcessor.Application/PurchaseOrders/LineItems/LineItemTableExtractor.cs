using System.Text.RegularExpressions;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;

/// <summary>Line-item candidates, row provenance and warnings of one document.</summary>
public sealed record LineItemExtraction(IReadOnlyList<FieldCandidate> Candidates, IReadOnlyList<LineItemRow> Rows, IReadOnlyList<ExtractionWarning> Warnings);

/// <summary>
/// Proposes line-item candidates and row provenance. Like field strategies it only proposes: the existing resolver
/// decides, and the result assembles the line items from the selected candidates.
/// </summary>
public interface ILineItemExtractor
{
    ExtractionStrategyId Id { get; }

    LineItemExtraction Extract(PurchaseOrderExtractionContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Phase 6c: core line-item fields from the Phase 6b table structure (<see cref="LineItemTableDetector"/>): line
/// number, item code, item revision, description, quantity, unit of measure, unit price, pricing quantity, line
/// amount and (when explicitly present) supplier item code. Every candidate keeps the printed text (<c>rawText</c>)
/// and evidence on the words of its cell.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Values come only from a row's <b>anchor</b> line (its first line) and, for descriptions and supplier item
/// codes, from its continuation lines. Release rows, release statuses, notes, separators and totals lines are never
/// read as line-item fields; release quantities are not ordered quantities.</item>
/// <item>Numbers use the header amount parser: an ambiguous number ("1,375") gives one candidate per reading, so the
/// field becomes ambiguous and the result requires review.</item>
/// <item>Quantity and unit glued as printed ("12.00EA") are split; a unit ending in "-" continues with the word
/// directly below it on the next row line ("EA-" + "sqm" → "EA-sqm").</item>
/// <item>"45.00/100" is a unit price of 45.00 with a pricing quantity of 100; a price without "/" gives no pricing
/// quantity (it is not assumed to be 1).</item>
/// <item>A currency is taken only when printed on the line: in the cell (ISO code or unambiguous symbol) or in the line's
/// currency column; the header currency is never inherited by line items.</item>
/// <item>Phase 6d, only when printed: discount amount/percent and tax amount/rate from their columns (a "%" in an
/// amount column makes it the percentage; nothing is calculated); the delivery date from a delivery-date column and
/// from the release schedule only when exactly one release is dated (several: no date, warning
/// <c>LineItems.MultipleReleaseDates</c>).</item>
/// <item>An "Item" column (see <see cref="TableColumnKind.Item"/>) is decided by its values (<see cref="ItemColumnResolver"/>); without values it gives no field and a warning.</item>
/// </list>
/// </remarks>
public sealed partial class LineItemTableExtractor : ILineItemExtractor
{
    private static readonly ExtractionStrategyId CellRule = new("lineItems.table.cell");
    private static readonly ExtractionStrategyId ContinuationRule = new("lineItems.table.continuation");

    /// <summary>A part code split from the start of the description cell (tables without an item-code column).</summary>
    private static readonly ExtractionStrategyId DescriptionCodeRule = new("lineItems.table.descriptionCode");
    private static readonly ExtractionStrategyId WrapRule = new("lineItems.table.wrap");
    private static readonly ExtractionStrategyId RowRule = new("lineItems.table.row");
    private static readonly ExtractionStrategyId ReleaseRule = new("lineItems.table.release");

    public ExtractionStrategyId Id { get; } = new("lineItems.table");

    public LineItemExtraction Extract(PurchaseOrderExtractionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var table = LineItemTableDetector.Detect(context);
        if (table is null)
        {
            return new LineItemExtraction([], [], [new ExtractionWarning("LineItems.NoTable", "No line-item table was found; no line items were extracted.")]);
        }

        // An "Item" column the header left ambiguous is decided by its values (1, 2, 3 … = line number, else item code).
        table = ItemColumnResolver.Resolve(table);

        var warnings = table.Headers
            .Where(header => header.Columns.Any(column => column.Has(TableColumnKind.Item)))
            .Select(header => header.PageNumber)
            .Distinct()
            .Select(page => new ExtractionWarning(
                "LineItems.AmbiguousColumn",
                "An \"Item\" column may hold the item code or the line number; no field was taken from it.",
                pageNumber: page))
            .ToList();

        // Text above the first row of a page that does not repeat the header (D2): kept, reported, never attached.
        warnings.AddRange(table.Lines
            .Where(line => line.Kind == TableLineKind.UnattachedContinuation)
            .GroupBy(line => line.PageNumber)
            .Select(page => new ExtractionWarning(
                "LineItems.UnattachedContinuation",
                $"{page.Count()} line(s) above the first row on page {page.Key} (a page without a repeated table header) could not be attached to a line item: \"{string.Join(" / ", page.Select(line => line.Text))}\".",
                pageNumber: page.Key)));

        var candidates = new List<FieldCandidate>();
        var rows = new List<LineItemRow>(table.Rows.Count);
        foreach (var row in table.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            new RowReader(context, row, candidates, warnings).Read();
            rows.Add(Provenance(context, row));
        }

        return new LineItemExtraction(candidates, rows, warnings);
    }

    /// <summary>The row's words (all its lines) and their envelope, per page.</summary>
    private static LineItemRow Provenance(PurchaseOrderExtractionContext context, TableRow row)
    {
        var regions = row.AllLines
            .GroupBy(line => line.PageNumber)
            .OrderBy(page => page.Key)
            .Select(page =>
            {
                var indexes = page.SelectMany(line => line.Line.Words).Select(word => word.Index).Distinct().Order().ToList();
                var evidence = context.CreateEvidence(page.Key, indexes, RowRule);
                return new LineItemRowRegion(page.Key, evidence.Words, evidence.BoundingBox);
            })
            .ToList();
        return new LineItemRow(row.Index, regions);
    }

    /// <summary>A quantity with an optional glued unit: "12.00EA", "10,00EA-", "5".</summary>
    [GeneratedRegex(@"^(?<number>[+-]?\d[\d.,']*)(?<unit>[A-Za-z][A-Za-z0-9]*-?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex GluedQuantity();

    /// <summary>A unit of measure token: "EA", "PCS", "kg", "m2".</summary>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9]{0,7}-?$", RegexOptions.CultureInvariant)]
    private static partial Regex UnitToken();

    /// <summary>A price with its pricing quantity: "37,50000/1", "12.50/100".</summary>
    [GeneratedRegex(@"^(?<price>[^/]+)/(?<per>\d[\d.,]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex PricePerQuantity();

    /// <summary>
    /// A part code printed at the start of a description ("DTK-001 - Copper coupon"): 4–30 characters of capital
    /// letters, digits and <c>- _ . /</c>, with at least one letter and one digit.
    /// </summary>
    [GeneratedRegex(@"^(?=[A-Z0-9._/-]{4,30}$)(?=.*[A-Z])(?=.*\d)[A-Z0-9][A-Z0-9._/-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex EmbeddedItemCode();

    /// <summary>An explicit supplier item code line: "Supplier Part: AB-12", "Vendor Item No ABC".</summary>
    [GeneratedRegex(@"^(?:supplier|vendor)\s+(?:part|item)(?:\s*(?:no\.?|number|#))?\s*[:#]?\s*\S+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SupplierItemLine();

    /// <summary>
    /// Description lines joined with a space, except after a line that ends in a word broken at a hyphen
    /// ("FLEX-" / "GRIP" → "FLEX-GRIP"): the hyphen is kept, only the line-break space is dropped. A standalone
    /// "-" keeps its spaces. The raw text keeps the printed lines.
    /// </summary>
    internal static string JoinDescription(IReadOnlyList<string> lines)
    {
        var text = new System.Text.StringBuilder(lines[0]);
        for (var index = 1; index < lines.Count; index++)
        {
            var previous = lines[index - 1];
            var brokenWord = previous.Length > 1 && previous[^1] == '-' && previous[^2] != ' ' && lines[index].Length > 0 && char.IsLetterOrDigit(lines[index][0]);
            text.Append(brokenWord ? "" : " ").Append(lines[index]);
        }

        return text.ToString();
    }

    private sealed class RowReader(PurchaseOrderExtractionContext context, TableRow row, List<FieldCandidate> candidates, List<ExtractionWarning> warnings)
    {
        private TableLine Anchor => row.Anchor;

        /// <summary>The ISO code printed in the line's own currency column ("Currency", "Curr"), if any (Phase 6d).</summary>
        private CurrencyCode? LineCurrency => Anchor.CellOf(TableColumnKind.Currency) is { } cell
            ? cell.Words.Select(word => RegionalData.Currency(word.Text)).FirstOrDefault(code => code is not null)
            : null;

        public void Read()
        {
            if (Anchor.CellOf(TableColumnKind.LineNumber) is { } lineNumber)
            {
                AddText("lineNumber", lineNumber.Text, Anchor.PageNumber, lineNumber.Words, CellRule);
            }
            else if (row.Header.Columns.Any(column => column.Has(TableColumnKind.LineNumber)))
            {
                // The row was recognised from its printed numbers (Phase 6e) but its line number was not read: it is
                // kept with its other fields; the line number is not invented (Phase 6f decision D1).
                warnings.Add(new ExtractionWarning(
                    "LineItems.LineNumberMissing",
                    "The row was recognised from its quantity and amount cells, but no line number was read; the line number is left empty.",
                    FieldPath.LineItem(row.Index, "lineNumber"),
                    Anchor.PageNumber));
            }

            ReadItem();
            ReadQuantity();
            ReadUnitPrice();
            if (Anchor.CellOf(TableColumnKind.LineAmount) is { } amount && FirstNumber(amount) is { } amountWord)
            {
                foreach (var money in Amounts(amountWord.Text, amount.Words))
                {
                    Add("lineAmount", FieldValue.FromMoney(money), [(Anchor.PageNumber, amount.Words)], CellRule, amount.Text);
                }
            }

            // Phase 6d: optional fields, only when printed.
            ReadPercentOrAmount(TableColumnKind.DiscountPercent, TableColumnKind.DiscountAmount, "discountPercent", "discountAmount");
            ReadPercentOrAmount(TableColumnKind.TaxRate, TableColumnKind.TaxAmount, "taxRatePercent", "taxAmount");
            ReadDeliveryDate();
            ReadReleases();
        }

        /// <summary>
        /// Discount or tax: a percent column ("Disc %", "VAT %", "Tax Rate") gives a percentage; an amount column
        /// ("Discount", "Tax", "VAT") gives an amount, or a percentage when the cell itself prints "%". Nothing is
        /// derived from other values (no rate × amount), and a cell without a number ("Yes", "-") gives nothing.
        /// </summary>
        private void ReadPercentOrAmount(TableColumnKind percentKind, TableColumnKind amountKind, string percentField, string amountField)
        {
            var percentCell = Anchor.CellOf(percentKind);
            if (percentCell is not null)
            {
                AddPercent(percentField, percentCell);
            }

            if (Anchor.CellOf(amountKind) is not { } amountCell || amountCell.Column == percentCell?.Column || FirstNumber(amountCell) is not { } word)
            {
                return;
            }

            if (amountCell.Text.Contains('%', StringComparison.Ordinal))
            {
                AddPercent(percentField, amountCell);
                return;
            }

            foreach (var money in Amounts(word.Text, amountCell.Words))
            {
                Add(amountField, FieldValue.FromMoney(money), [(Anchor.PageNumber, amountCell.Words)], CellRule, amountCell.Text);
            }
        }

        private void AddPercent(string field, TableCell cell)
        {
            if (FirstNumber(cell) is not { } word)
            {
                return;
            }

            var number = word.Text.Trim('(', ')').TrimEnd('%').Trim();
            foreach (var percent in HeaderValueParsers.Amounts(number, out var symbol))
            {
                if (symbol is null)
                {
                    Add(field, FieldValue.FromDecimal(percent), [(Anchor.PageNumber, cell.Words)], CellRule, cell.Text);
                }
            }
        }

        /// <summary>
        /// The delivery date: from a delivery-date column of the line, and from the release schedule when the line has
        /// <b>exactly one</b> dated release (an ambiguous date such as "11/4/2026" gives one candidate per reading and
        /// stays unresolved), or several dated releases whose dates are all unambiguous and identical (that date, with
        /// evidence on every release date). Different or ambiguous dates among several releases give no date and a
        /// <c>LineItems.MultipleReleaseDates</c> warning; the releases stay in the row's provenance.
        /// </summary>
        private void ReadDeliveryDate()
        {
            if (Anchor.CellOf(TableColumnKind.DeliveryDate) is { } cell)
            {
                AddDates(cell, Anchor.PageNumber, CellRule);
            }

            var dated = row.Releases
                .SelectMany(block => block.Entries)
                .Select(entry => entry.Row)
                .Select(line => (Line: line, Cell: line.CellOf(TableColumnKind.ReleaseDueDate)))
                .Where(item => item.Cell is not null && !string.IsNullOrWhiteSpace(item.Cell.Text))
                .ToList();

            if (dated.Count == 1)
            {
                AddDates(dated[0].Cell!, dated[0].Line.PageNumber, ReleaseRule);
                return;
            }

            if (dated.Count == 0)
            {
                return;
            }

            // Several dated releases (D2): their common date only when every date has exactly one reading and all are
            // equal; the evidence references every release date. Different or ambiguous dates give no date.
            var readings = dated.Select(item => HeaderValueParsers.Dates(item.Cell!.Text)).ToList();
            if (readings.All(dates => dates.Count == 1) && readings.Select(dates => dates[0]).Distinct().Count() == 1)
            {
                Add(
                    "deliveryDate",
                    FieldValue.FromDate(readings[0][0]),
                    dated.Select(item => (item.Line.PageNumber, item.Cell!.Words)).ToList(),
                    ReleaseRule,
                    string.Join('\n', dated.Select(item => item.Cell!.Text)));
                return;
            }

            var reason = readings.Any(dates => dates.Count != 1) ? "not all of them are unambiguous dates" : "their dates differ";
            warnings.Add(new ExtractionWarning(
                "LineItems.MultipleReleaseDates",
                $"The line has {dated.Count} dated releases and {reason}; no delivery date is taken from them.",
                FieldPath.LineItem(row.Index, "deliveryDate"),
                Anchor.PageNumber));
        }

        private void AddDates(TableCell cell, int page, ExtractionStrategyId rule)
        {
            foreach (var date in HeaderValueParsers.Dates(cell.Text))
            {
                Add("deliveryDate", FieldValue.FromDate(date), [(page, cell.Words)], rule, cell.Text);
            }
        }

        /// <summary>
        /// Item code, revision, description and supplier item code. In a combined "Part/Rev/Description" column the
        /// anchor line holds the part (and, as "PART / REV", the revision); further words on it and the
        /// continuation lines are the description.
        /// </summary>
        private void ReadItem()
        {
            var description = new List<(int Page, IReadOnlyList<LayoutWord> Words)>();
            var item = Anchor.CellOf(TableColumnKind.ItemCode);
            var combined = item is not null && item.Column.Has(TableColumnKind.Description);
            if (item is not null)
            {
                if (combined)
                {
                    var words = item.Words;
                    var revision = words.Count >= 3 && words[1].Text == "/" && item.Column.Has(TableColumnKind.Revision);
                    AddText("itemCode", words[0].Text, Anchor.PageNumber, [words[0]], CellRule);
                    if (revision)
                    {
                        AddText("itemRevision", words[2].Text, Anchor.PageNumber, [words[2]], CellRule);
                    }

                    var rest = words.Skip(revision ? 3 : 1).ToList();
                    if (rest.Count > 0)
                    {
                        description.Add((Anchor.PageNumber, rest));
                    }
                }
                else
                {
                    AddText("itemCode", item.Text, Anchor.PageNumber, item.Words, CellRule);
                }
            }

            if (Anchor.CellOf(TableColumnKind.Revision) is { } revisionCell && revisionCell.Column != item?.Column)
            {
                AddText("itemRevision", revisionCell.Text, Anchor.PageNumber, revisionCell.Words, CellRule);
            }

            if (Anchor.CellOf(TableColumnKind.SupplierItemCode) is { } supplier)
            {
                AddText("supplierItemCode", supplier.Text, Anchor.PageNumber, supplier.Words, CellRule);
            }

            if (!combined && Anchor.CellOf(TableColumnKind.Description) is { } anchorDescription)
            {
                // Tables without an item-code column often print the customer's part code at the start of the
                // description, separated by a dash ("DTK-001 - Copper coupon"): it becomes the item code.
                var words = anchorDescription.Words;
                var noCodeColumn = !row.Header.Columns.Any(column => column.Has(TableColumnKind.ItemCode));
                if (noCodeColumn && words.Count >= 3 && EmbeddedItemCode().IsMatch(words[0].Text) && words[1].Text is "-" or "–")
                {
                    AddText("itemCode", words[0].Text, Anchor.PageNumber, [words[0]], DescriptionCodeRule);
                    words = words.Skip(2).ToList();
                }

                description.Add((Anchor.PageNumber, words));
            }

            foreach (var line in row.Lines.Skip(1))
            {
                if (line.CellOf(TableColumnKind.Description) is not { } cell)
                {
                    continue;
                }

                if (SupplierItemLine().IsMatch(cell.Text))
                {
                    var value = cell.Words[^1];
                    var code = value.Text.Contains(':', StringComparison.Ordinal) ? value.Text[(value.Text.LastIndexOf(':') + 1)..] : value.Text;
                    AddText("supplierItemCode", code, line.PageNumber, [value], ContinuationRule);
                    continue;
                }

                description.Add((line.PageNumber, cell.Words));
            }

            if (description.Count > 0)
            {
                var text = JoinDescription(description.Select(part => HeaderCandidates.Join(part.Words)).ToList());
                var raw = string.Join('\n', description.Select(part => HeaderCandidates.Join(part.Words)));
                Add("description", FieldValue.FromText(text), description, description.Count > 1 ? ContinuationRule : CellRule, raw);
            }
        }

        /// <summary>Quantity and unit of measure from the quantity cell (glued "12.00EA", "12.00 EA" or the number alone).</summary>
        private void ReadQuantity()
        {
            if (Anchor.CellOf(TableColumnKind.Quantity) is not { } cell)
            {
                return;
            }

            string? number = null;
            string? unit = null;
            LayoutWord? unitWord = null;
            var glued = cell.Words.Count == 1 ? GluedQuantity().Match(cell.Words[0].Text) : Match.Empty;
            if (glued.Success)
            {
                number = glued.Groups["number"].Value;
                unit = glued.Groups["unit"].Success ? glued.Groups["unit"].Value : null;
                unitWord = cell.Words[0];
            }
            else if (cell.Words.Count == 2 && LineItemTableDetector.IsNumber(cell.Words[0].Text) && UnitToken().IsMatch(cell.Words[1].Text))
            {
                number = cell.Words[0].Text;
                unit = cell.Words[1].Text;
                unitWord = cell.Words[1];
            }

            if (number is null)
            {
                return;
            }

            foreach (var quantity in HeaderValueParsers.Amounts(number, out var symbol))
            {
                if (symbol is null)
                {
                    Add("quantity", FieldValue.FromDecimal(quantity), [(Anchor.PageNumber, cell.Words)], CellRule, cell.Text);
                }
            }

            if (unit is not null && unitWord is not null)
            {
                // A unit ending in "-" whose continuation the layout places directly below is one unit ("EA-" + "sqm"
                // → "EA-sqm"); rawText keeps the printed lines and the evidence references both words.
                if (unit.EndsWith('-') && WrappedUnitPart(unitWord) is { } wrapped)
                {
                    Add("unitOfMeasure", FieldValue.FromText(unit + wrapped.Text), [(Anchor.PageNumber, [unitWord, wrapped])], WrapRule, unitWord.Text + "\n" + wrapped.Text);
                }
                else
                {
                    AddText("unitOfMeasure", unit, Anchor.PageNumber, [unitWord], CellRule);
                }
            }
            else if (Anchor.CellOf(TableColumnKind.UnitOfMeasure) is { } unitCell && unitCell.Column != cell.Column)
            {
                AddText("unitOfMeasure", unitCell.Text, Anchor.PageNumber, unitCell.Words, CellRule);
            }
        }

        /// <summary>
        /// The continuation of a hyphen-wrapped unit, when the layout establishes it: a letters-only word on the next row
        /// line of the same page, overlapping the unit horizontally, whose top is within 1.5 line heights below the
        /// unit; of several, the one with the nearest baseline. Otherwise null (the unit stays as printed).
        /// </summary>
        private LayoutWord? WrappedUnitPart(LayoutWord unitWord)
        {
            var next = row.Lines.Skip(1).FirstOrDefault();
            if (next is null || next.PageNumber != Anchor.PageNumber)
            {
                return null;
            }

            var maxGap = 1.5 * Anchor.Line.Height;
            return next.Line.Words
                .Where(word => Math.Min(word.Right, unitWord.Right) - Math.Max(word.Left, unitWord.Left) > 0
                    && word.Text.All(char.IsLetter)
                    && unitWord.Bottom - word.Top >= -maxGap && unitWord.Bottom - word.Top <= maxGap)
                .OrderByDescending(word => word.Bottom)
                .FirstOrDefault();
        }

        /// <summary>Unit price and, when printed as "price/quantity", the pricing quantity.</summary>
        private void ReadUnitPrice()
        {
            if (Anchor.CellOf(TableColumnKind.UnitPrice) is not { } cell || FirstNumber(cell) is not { } word)
            {
                return;
            }

            var perQuantity = PricePerQuantity().Match(word.Text);
            var priceText = perQuantity.Success ? perQuantity.Groups["price"].Value : word.Text;
            foreach (var price in Amounts(priceText, cell.Words))
            {
                Add("unitPrice", FieldValue.FromMoney(price), [(Anchor.PageNumber, cell.Words)], CellRule, cell.Text);
            }

            if (perQuantity.Success)
            {
                foreach (var quantity in HeaderValueParsers.Amounts(perQuantity.Groups["per"].Value, out var symbol))
                {
                    if (symbol is null)
                    {
                        Add("pricingQuantity", FieldValue.FromDecimal(quantity), [(Anchor.PageNumber, [word])], CellRule, cell.Text);
                    }
                }
            }
        }

        private static LayoutWord? FirstNumber(TableCell cell) => cell.Words.FirstOrDefault(word => LineItemTableDetector.IsNumber(word.Text));

        /// <summary>
        /// Amount readings of <paramref name="text"/>, with a currency only when printed on the line: in the cell itself
        /// (ISO code or unambiguous symbol), otherwise in the line's currency column. Never the header currency.
        /// </summary>
        private IEnumerable<Money> Amounts(string text, IReadOnlyList<LayoutWord> cellWords)
        {
            var amounts = HeaderValueParsers.Amounts(text, out var symbol);
            var currency = symbol is not null ? RegionalData.CurrencyForSymbol(symbol) : null;
            currency ??= cellWords
                .Select(word => RegionalData.Currency(word.Text) ?? (RegionalData.IsCurrencySymbol(word.Text) ? RegionalData.CurrencyForSymbol(word.Text) : null))
                .FirstOrDefault(code => code is not null);
            currency ??= LineCurrency;
            return amounts.Select(amount => new Money(amount, currency));
        }

        private void AddText(string property, string text, int page, IReadOnlyList<LayoutWord> words, ExtractionStrategyId rule)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                Add(property, FieldValue.FromText(text), [(page, words)], rule, text);
            }
        }

        private void Add(string property, FieldValue value, IReadOnlyList<(int Page, IReadOnlyList<LayoutWord> Words)> parts, ExtractionStrategyId rule, string rawText) =>
            Add(FieldPath.LineItem(row.Index, property), value, parts, rule, rawText);

        private void Add(FieldPath field, FieldValue value, IReadOnlyList<(int Page, IReadOnlyList<LayoutWord> Words)> parts, ExtractionStrategyId rule, string rawText)
        {
            var evidence = parts
                .GroupBy(part => part.Page)
                .OrderBy(page => page.Key)
                .Select(page => context.CreateEvidence(page.Key, page.SelectMany(part => part.Words).Select(word => word.Index).Distinct().ToList(), rule))
                .ToList();
            candidates.Add(new FieldCandidate(CandidateId.New(), field, value, evidence, rule, confidence: null, rawText: rawText));
        }

        /// <summary>
        /// Track F: the line's release schedule, one release per release row in document order (across release blocks
        /// and page breaks): release number, due date (an ambiguous date gives one candidate per reading), quantity and
        /// unit ("10.00EA", "1,00EA-" + wrapped "sqm") and the status printed for it ("Closed"). Every value is a normal
        /// candidate with evidence, so ambiguity, conventions and review work as for any other field.
        /// </summary>
        private void ReadReleases()
        {
            var entries = row.Releases.SelectMany(block => block.Entries).ToList();
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                var line = entry.Row;
                var page = line.PageNumber;
                FieldPath Path(string property) => FieldPath.Release(row.Index, index, property);

                if (line.CellOf(TableColumnKind.ReleaseNumber) is { } number && !string.IsNullOrWhiteSpace(number.Text))
                {
                    Add(Path("releaseNumber"), FieldValue.FromText(number.Text.Trim()), [(page, number.Words)], ReleaseRule, number.Text);
                }

                if (line.CellOf(TableColumnKind.ReleaseDueDate) is { } due && !string.IsNullOrWhiteSpace(due.Text))
                {
                    foreach (var date in HeaderValueParsers.Dates(due.Text))
                    {
                        Add(Path("dueDate"), FieldValue.FromDate(date), [(page, due.Words)], ReleaseRule, due.Text);
                    }
                }

                if (line.CellOf(TableColumnKind.ReleaseQuantity) is { Words.Count: > 0 } quantity)
                {
                    ReadReleaseQuantity(entry, quantity, Path);
                }

                var statusWords = entry.Statuses.SelectMany(status => status.Line.Words).ToList();
                if (statusWords.Count > 0)
                {
                    var text = string.Join(' ', entry.Statuses.Select(status => status.Text));
                    Add(Path("status"), FieldValue.FromText(text), entry.Statuses.Select(status => (status.PageNumber, (IReadOnlyList<LayoutWord>)status.Line.Words)).ToList(), ReleaseRule, text);
                }
            }
        }

        private void ReadReleaseQuantity(ReleaseEntry entry, TableCell cell, Func<string, FieldPath> path)
        {
            var page = entry.Row.PageNumber;
            string? number = null;
            LayoutWord? unitWord = null;
            if (GluedQuantity().Match(cell.Words[0].Text) is { Success: true } glued)
            {
                number = glued.Groups["number"].Value;
                unitWord = glued.Groups["unit"].Success ? cell.Words[0] : null;
            }

            if (cell.Words.Count == 2 && LineItemTableDetector.IsNumber(cell.Words[0].Text) && UnitToken().IsMatch(cell.Words[1].Text))
            {
                (number, unitWord) = (cell.Words[0].Text, cell.Words[1]);
            }

            if (number is null)
            {
                return;
            }

            foreach (var quantity in HeaderValueParsers.Amounts(number, out var symbol))
            {
                if (symbol is null)
                {
                    Add(path("quantity"), FieldValue.FromDecimal(quantity), [(page, cell.Words)], ReleaseRule, cell.Text);
                }
            }

            if (unitWord is null)
            {
                return;
            }

            var unit = unitWord == cell.Words[0] ? GluedQuantity().Match(unitWord.Text).Groups["unit"].Value : unitWord.Text;

            // A hyphen-wrapped unit continues on the release's continuation line, overlapping the unit ("EA-" + "sqm").
            var wrapped = unit.EndsWith('-')
                ? entry.Continuations.Where(line => line.PageNumber == page).SelectMany(line => line.Line.Words)
                    .FirstOrDefault(word => word.Text.All(char.IsLetter) && Math.Min(word.Right, unitWord.Right) - Math.Max(word.Left, unitWord.Left) > 0)
                : null;
            if (wrapped is not null)
            {
                Add(path("unitOfMeasure"), FieldValue.FromText(unit + wrapped.Text), [(page, [unitWord, wrapped])], WrapRule, unitWord.Text + "\n" + wrapped.Text);
            }
            else
            {
                Add(path("unitOfMeasure"), FieldValue.FromText(unit), [(page, [unitWord])], ReleaseRule, unitWord.Text);
            }
        }
    }
}
