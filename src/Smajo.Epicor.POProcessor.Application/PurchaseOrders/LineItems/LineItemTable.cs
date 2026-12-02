using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;

/// <summary>
/// A column of a table header: its kinds (a combined header such as "Part Number/Rev/Description" has several), the
/// header words that define it and its horizontal extent. Coordinates are visible-page points.
/// </summary>
/// <param name="Index">Zero-based position, left to right.</param>
/// <param name="Kinds">What the column holds, as stated by the header, in header order.</param>
/// <param name="HeaderWords">The header words of the column (one or two header lines).</param>
/// <param name="LowerBound">Left boundary: midpoint to the previous column, or negative infinity.</param>
/// <param name="UpperBound">Right boundary: midpoint to the next column, or positive infinity.</param>
internal sealed record TableColumn(int Index, IReadOnlyList<TableColumnKind> Kinds, IReadOnlyList<LayoutWord> HeaderWords, double LowerBound, double UpperBound)
{
    public double Left => HeaderWords.Min(word => word.Left);

    public double Right => HeaderWords.Max(word => word.Right);

    public bool Has(TableColumnKind kind) => Kinds.Contains(kind);

    public override string ToString() => string.Join('/', Kinds);
}

/// <summary>A run of words of one line assigned to one column. The text is not interpreted in Phase 6b.</summary>
internal sealed record TableCell(TableColumn Column, IReadOnlyList<LayoutWord> Words)
{
    public string Text => string.Join(' ', Words.Select(word => word.Text));
}

/// <summary>The role of a line inside a line-item table.</summary>
internal enum TableLineKind
{
    /// <summary>The first column header of the table.</summary>
    Header,

    /// <summary>A later column header (the next page or before every row, as on Epicor forms).</summary>
    RepeatedHeader,

    /// <summary>The first line of a row (its anchor: a line-number cell, or an item and a quantity/amount cell).</summary>
    RowStart,

    /// <summary>A further line of a row body: wrapped description, wrapped unit, item notes.</summary>
    Continuation,

    /// <summary>A separator line ("- Shipping Release Requirement -", "-----").</summary>
    Separator,

    /// <summary>A line after a separator that is neither a release header nor a release row.</summary>
    Note,

    /// <summary>The column header of a release (delivery-schedule) sub-table.</summary>
    ReleaseHeader,

    /// <summary>A line of a release sub-table that starts a release (a release-number token in the release column).</summary>
    ReleaseRow,

    /// <summary>
    /// A release sub-table line without a release number: a wrapped unit ("sqm") or a status ("Closed"). Which release
    /// it belongs to is decided by field extraction (Phase 6c), not here.
    /// </summary>
    ReleaseContinuation,

    /// <summary>A totals line (Subtotal, Tax, Freight, Total …) that ends the table.</summary>
    Totals,

    /// <summary>A line between a header and the first row that belongs to no row.</summary>
    Unassigned,

    /// <summary>
    /// Text directly above the first row of a page that does not repeat the table header, in the item/description
    /// columns (for example the end of a description wrapped across the page break). Kept and reported
    /// (<c>LineItems.UnattachedContinuation</c>), never attached to a row: without a header, which row it continues is
    /// not established.
    /// </summary>
    UnattachedContinuation,
}

/// <summary>A classified line of the table with its cells (assigned to the columns of the governing header).</summary>
/// <param name="PageNumber">The page of the line.</param>
/// <param name="Line">The layout line (its words reference the page's word list).</param>
/// <param name="Kind">The role of the line.</param>
/// <param name="Cells">The line's words by column; empty for header lines.</param>
/// <param name="RowIndex">The row the line belongs to, if any.</param>
internal sealed record TableLine(int PageNumber, LayoutLine Line, TableLineKind Kind, IReadOnlyList<TableCell> Cells, int? RowIndex)
{
    public string Text => string.Join(' ', Line.Words.Select(word => word.Text));

    public TableCell? CellOf(TableColumnKind kind) => Cells.FirstOrDefault(cell => cell.Column.Has(kind));
}

/// <summary>A column header occurrence: one or two lines (a wrapped header) and the column model it defines.</summary>
internal sealed record TableHeader(int PageNumber, IReadOnlyList<LayoutLine> Lines, IReadOnlyList<TableColumn> Columns, bool IsRepeat)
{
    /// <summary>The line height used as the distance unit below this header.</summary>
    public double LineHeight => Lines[0].Height;

    /// <summary>The column kinds left to right, used to recognise a repetition of the same header.</summary>
    public IReadOnlyList<TableColumnKind> Signature => Columns.SelectMany(column => column.Kinds).ToList();
}

/// <summary>A release (delivery-schedule) sub-table of a row: its header line, its own columns and its lines.</summary>
internal sealed record ReleaseBlock(TableLine HeaderLine, IReadOnlyList<TableColumn> Columns, IReadOnlyList<TableLine> Lines)
{
    /// <summary>The releases of the block: each release row with its attached status lines and continuation lines.</summary>
    public IReadOnlyList<ReleaseEntry> Entries => Structure().Entries;

    /// <summary>Release lines that could not be attached to a release (kept, never discarded).</summary>
    public IReadOnlyList<TableLine> Notes => Structure().Notes;

    /// <summary>
    /// A status line ("Closed") is a release continuation whose words lie only in the release-number column. It is
    /// attached to the release row <b>directly</b> below it in this block (same column, nothing in between); a status
    /// followed by another line or by nothing stays an unattached note. Any other continuation (a wrapped unit such as
    /// "sqm") belongs to the release row above it, or is a note when there is none.
    /// </summary>
    private (List<ReleaseEntry> Entries, List<TableLine> Notes) Structure()
    {
        var entries = new List<ReleaseEntry>();
        var notes = new List<TableLine>();
        var pending = new List<TableLine>();
        foreach (var line in Lines)
        {
            if (line.Kind == TableLineKind.ReleaseRow)
            {
                entries.Add(new ReleaseEntry(line, [.. pending], []));
                pending.Clear();
                continue;
            }

            if (line.Cells.Count > 0 && line.Cells.All(cell => cell.Column.Has(TableColumnKind.ReleaseNumber)))
            {
                pending.Add(line);
                continue;
            }

            notes.AddRange(pending);
            pending.Clear();
            if (entries.Count > 0)
            {
                entries[^1] = entries[^1] with { Continuations = [.. entries[^1].Continuations, line] };
            }
            else
            {
                notes.Add(line);
            }
        }

        notes.AddRange(pending);
        return (entries, notes);
    }
}

/// <summary>One release of a release block: its row, the status lines attached to it and its continuation lines.</summary>
internal sealed record ReleaseEntry(TableLine Row, IReadOnlyList<TableLine> Statuses, IReadOnlyList<TableLine> Continuations);

/// <summary>
/// One line-item row: identity (document-order index), the header that governs it, its body lines (the anchor
/// line and its continuations, possibly on two pages), separators and notes, and its release sub-tables.
/// </summary>
internal sealed record TableRow(int Index, TableHeader Header, IReadOnlyList<TableLine> Lines, IReadOnlyList<TableLine> Notes, IReadOnlyList<ReleaseBlock> Releases)
{
    public TableLine Anchor => Lines[0];

    /// <summary>All lines of the row (body, notes and release blocks), in document order.</summary>
    public IReadOnlyList<TableLine> AllLines => Lines.Concat(Notes).Concat(Releases.SelectMany(release => release.Lines.Prepend(release.HeaderLine)))
        .OrderBy(line => line.PageNumber).ThenByDescending(line => line.Line.Top).ToList();

    /// <summary>The pages the row occupies (more than one when it continues after a page break).</summary>
    public IReadOnlyList<int> Pages => AllLines.Select(line => line.PageNumber).Distinct().Order().ToList();
}

/// <summary>Why the table stopped on a page.</summary>
internal enum TableEndReason
{
    /// <summary>A totals line (see <see cref="TableLineKind.Totals"/>); the table is complete.</summary>
    Totals,

    /// <summary>A vertical gap larger than the table's line spacing (for example before a page footer).</summary>
    Gap,

    /// <summary>The page ended; the table may continue after a header on the next page.</summary>
    PageEnd,
}

/// <summary>
/// The part of the table on one page: from a header (or, with <paramref name="WithoutHeader"/>, from a strong row start
/// on a page that does not repeat the header, using the previous header's columns) to where it ended.
/// </summary>
internal sealed record TableSegment(int PageNumber, TableHeader StartHeader, TableEndReason EndReason, TableLine? EndLine, bool WithoutHeader = false);

/// <summary>
/// The structure of a document's line-item table (Phase 6b): headers, classified lines, rows and per-page segments.
/// Values are not interpreted; this is the input for field extraction (Phase 6c).
/// </summary>
internal sealed record LineItemTable(
    IReadOnlyList<TableHeader> Headers,
    IReadOnlyList<TableLine> Lines,
    IReadOnlyList<TableRow> Rows,
    IReadOnlyList<TableSegment> Segments);

/// <summary>
/// Resolves "Item" columns (<see cref="TableColumnKind.Item"/>) that the header left ambiguous from the values of the
/// rows: a value with anything but digits and dots (letters, brackets, dashes) means item code, because a line number
/// never looks like that; two or more whole numbers in a strict sequence 1, 2, 3 … (or 10, 20, 30 …) mean line number.
/// Anything else (a single number, numbers out of sequence, "1.1"-style numbers, no values) stays ambiguous. The table
/// is rebuilt with the resolved columns; every line and header is mapped once, so shared references stay shared.
/// </summary>
internal static class ItemColumnResolver
{
    public static LineItemTable Resolve(LineItemTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var itemColumns = table.Headers.SelectMany(header => header.Columns).Where(column => column.Has(TableColumnKind.Item)).ToList();
        if (itemColumns.Count == 0)
        {
            return table;
        }

        var columnMap = new Dictionary<TableColumn, TableColumn>(ReferenceEqualityComparer.Instance);
        foreach (var group in itemColumns.GroupBy(column => column.Index))
        {
            var values = table.Rows
                .Select(row => row.Anchor.Cells.FirstOrDefault(cell => cell.Column.Has(TableColumnKind.Item) && cell.Column.Index == group.Key)?.Text)
                .OfType<string>()
                .ToList();
            if (KindFromValues(values) is not { } kind)
            {
                continue;
            }

            foreach (var column in group)
            {
                columnMap[column] = column with { Kinds = column.Kinds.Select(existing => existing == TableColumnKind.Item ? kind : existing).ToList() };
            }
        }

        return columnMap.Count == 0 ? table : new Remapper(columnMap).Map(table);
    }

    /// <summary>ItemCode when a value has anything but digits and dots; LineNumber for 2+ whole numbers in strict 1/10 steps; otherwise null.</summary>
    public static TableColumnKind? KindFromValues(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var trimmed = values.Select(value => value.Trim()).Where(value => value.Length > 0).ToList();
        if (trimmed.Count == 0)
        {
            return null;
        }

        if (trimmed.Any(value => value.Any(character => !char.IsAsciiDigit(character) && character != '.')))
        {
            return TableColumnKind.ItemCode;
        }

        var numbers = trimmed
            .Select(value => int.TryParse(value.TrimEnd('.'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : (int?)null)
            .ToList();
        if (numbers.Any(number => number is null))
        {
            return null; // "1.1"-style numbering: not decided
        }

        var first = numbers[0]!.Value;
        var step = first is 1 or 10 ? first : 0;
        var sequence = numbers.Count >= 2 && step > 0 && numbers.Select((number, index) => number == first + (index * step)).All(matches => matches);
        return sequence ? TableColumnKind.LineNumber : null;
    }

    private sealed class Remapper(Dictionary<TableColumn, TableColumn> columns)
    {
        private readonly Dictionary<TableLine, TableLine> _lines = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<TableHeader, TableHeader> _headers = new(ReferenceEqualityComparer.Instance);

        public LineItemTable Map(LineItemTable table) => new(
            table.Headers.Select(Header).ToList(),
            table.Lines.Select(Line).ToList(),
            table.Rows.Select(row => row with
            {
                Header = Header(row.Header),
                Lines = row.Lines.Select(Line).ToList(),
                Notes = row.Notes.Select(Line).ToList(),
                Releases = row.Releases.Select(release => release with { HeaderLine = Line(release.HeaderLine), Lines = release.Lines.Select(Line).ToList() }).ToList(),
            }).ToList(),
            table.Segments.Select(segment => segment with { StartHeader = Header(segment.StartHeader), EndLine = segment.EndLine is null ? null : Line(segment.EndLine) }).ToList());

        private TableColumn Column(TableColumn column) => columns.TryGetValue(column, out var mapped) ? mapped : column;

        private TableHeader Header(TableHeader header)
        {
            if (!_headers.TryGetValue(header, out var mapped))
            {
                mapped = header with { Columns = header.Columns.Select(Column).ToList() };
                _headers[header] = mapped;
            }

            return mapped;
        }

        private TableLine Line(TableLine line)
        {
            if (!_lines.TryGetValue(line, out var mapped))
            {
                mapped = line with { Cells = line.Cells.Select(cell => cell with { Column = Column(cell.Column) }).ToList() };
                _lines[line] = mapped;
            }

            return mapped;
        }
    }
}
