using System.Text.RegularExpressions;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;

/// <summary>
/// Phase 6b: finds the line-item table of a document and segments it into rows, without interpreting any value.
/// Works on the layout lines of <see cref="HeaderLayout"/>, so PDF-text and OCR words are handled identically. All
/// distances are multiples of the line height; no page coordinates are hard-coded.
/// </summary>
/// <remarks>
/// <para><b>Header.</b> A line (or two closely stacked lines, for wrapped headers such as "Unit" over "Price") whose
/// tokens are column phrases of <see cref="LineItemColumnLabels.Main"/>, with at most one unmatched token and no
/// digits, giving at least three columns, at least one identifying column (line number, item, description) and at
/// least one quantity or amount column. A two-column header (quantity and identifying column) is accepted when the
/// rows below prove two unlabelled price/amount columns by quantity × price = amount (<see cref="InferAmountColumns"/>).
/// Words joined by "/" form one combined column ("Part Number/Rev/Description").
/// Every later header is recorded; one with the same column signature is a <see cref="TableLineKind.RepeatedHeader"/>
/// and redefines the column positions.</para>
/// <para><b>Columns.</b> A column spans its header words; its boundaries are the midpoints between neighbouring
/// columns (the first and last are open). Words of a line are grouped into segments at wide gaps (more than
/// <see cref="SegmentGapLineHeights"/> line heights) and between two numbers that lie under different column headers.
/// A segment that starts with a number and lies under a column header goes to the header it overlaps most (numbers are
/// often right-aligned); every other segment goes to the column that contains its left edge, so a long description,
/// including numbers in it, stays in one cell. A text segment under no header at all goes to the nearest header
/// (centred headers over left-aligned values).</para>
/// <para><b>Rows.</b> Lines below a header are classified in this order: header; totals (a Subtotal/Tax/Freight/
/// Charges/Total label with a colon or a following number, not inside an identifying column, ending the table); a
/// vertical gap above <see cref="EndGapLineHeights"/> line heights (ends the table on this page, for example before a
/// footer); release sub-table header (<see cref="LineItemColumnLabels.Release"/>, only inside a row); row start
/// (anchor); separator; otherwise a continuation, release row or note depending on the state. A row starts at a line
/// whose leftmost cell is a single line-number token in the line-number column; without a line-number column, at a
/// line with an identifying cell and a number in a quantity or amount column.</para>
/// <para><b>Pages.</b> The table resumes on a later page only at a header. A row left open by a page end or gap
/// continues when the first lines after that header are not a new row (a description wrapped across the break).
/// After a totals line no row continues.</para>
/// </remarks>
internal static partial class LineItemTableDetector
{
    /// <summary>Words further apart than this many line heights belong to different segments (cells) of a line.</summary>
    public const double SegmentGapLineHeights = 2.0;

    /// <summary>A vertical gap of more than this many header line heights ends the table on the page.</summary>
    public const double EndGapLineHeights = 8.0;

    /// <summary>The second line of a wrapped header starts within this many line heights below the first.</summary>
    public const double WrappedHeaderGapLineHeights = 1.0;

    /// <summary>Unattached continuation text above a header-less page's first row is at most this many line heights apart.</summary>
    public const double ContinuationGapLineHeights = 2.5;

    /// <summary>Header lines may contain at most this many tokens that are not column phrases.</summary>
    public const int MaxUnmatchedHeaderTokens = 1;

    private enum State
    {
        AfterHeader,
        InRow,
        AfterSeparator,
        InRelease,
    }

    /// <summary>The table of the document, or <see langword="null"/> when no line-item header is found.</summary>
    public static LineItemTable? Detect(PurchaseOrderExtractionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Detect(context.Pages.Select(HeaderLayout.Build).ToList());
    }

    /// <summary>The table of the given pages' layout lines (top to bottom per page), or <see langword="null"/>.</summary>
    public static LineItemTable? Detect(IReadOnlyList<IReadOnlyList<LayoutLine>> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var builder = new Builder();
        foreach (var lines in pages)
        {
            builder.Page(lines);
        }

        return builder.Build();
    }

    /// <summary>Assigns the words of <paramref name="line"/> to <paramref name="columns"/> (see the class remarks).</summary>
    public static IReadOnlyList<TableCell> Assign(IReadOnlyList<TableColumn> columns, LayoutLine line)
    {
        var segments = new List<List<LayoutWord>>();
        foreach (var word in line.Words.Where(word => !IsRuleGlyph(word.Text)))
        {
            var previous = segments.Count > 0 ? segments[^1][^1] : null;
            if (previous is null
                || word.Left - previous.Right > SegmentGapLineHeights * line.Height
                || (IsNumber(previous.Text) && IsNumber(word.Text)
                    && UnderHeader(columns, previous.Left, previous.Right) is { } previousColumn
                    && UnderHeader(columns, word.Left, word.Right) is { } wordColumn
                    && previousColumn != wordColumn))
            {
                segments.Add([word]);
            }
            else
            {
                segments[^1].Add(word);
            }
        }

        var cells = new List<TableCell>();
        foreach (var segment in segments)
        {
            var column = (IsNumber(segment[0].Text) ? UnderHeader(columns, segment[0].Left, segment[^1].Right) : null)
                ?? TextColumn(columns, segment[0].Left, segment[^1].Right);
            if (cells.Count > 0 && cells[^1].Column == column)
            {
                cells[^1] = cells[^1] with { Words = [.. cells[^1].Words, .. segment] };
            }
            else
            {
                cells.Add(new TableCell(column, segment));
            }
        }

        return cells;
    }

    /// <summary>
    /// Whether a word is only table-rule glyphs ("|", "¦", "│", "[", "]"), as OCR reads the grid lines of a scanned
    /// table. Such words are ignored for header matching and cells (Phase 6e); they still belong to the page's words.
    /// </summary>
    public static bool IsRuleGlyph(string text) =>
        text.Length > 0 && text.All(character => character is '|' or '¦' or '│' or '┃' or '[' or ']' or '‖');

    /// <summary>
    /// Whether a word looks like a number (quantities, amounts, dates, codes): it contains a digit and at least as many
    /// digits as letters. Used only to choose the column-assignment rule, never to interpret a value.
    /// </summary>
    public static bool IsNumber(string text)
    {
        var digits = text.Count(char.IsDigit);
        return digits > 0 && digits >= text.Count(char.IsLetter);
    }

    private static TableColumn ByPosition(IReadOnlyList<TableColumn> columns, double x) =>
        columns.FirstOrDefault(column => x < column.UpperBound) ?? columns[^1];

    /// <summary>
    /// The column of a text segment. A segment under its left-edge column's header stays there (long descriptions keep
    /// numbers and overhanging words in one cell). A segment under other headers only goes to the leftmost of them. A
    /// segment under no header goes to the header nearest to it: forms with centred headers print left-aligned values
    /// that start left of the midpoint between two headers ("ITEM #   DESCRIPTION" over "[code]   Product name").
    /// </summary>
    private static TableColumn TextColumn(IReadOnlyList<TableColumn> columns, double left, double right)
    {
        var byPosition = ByPosition(columns, left);
        var overlapped = columns.Where(column => Math.Min(right, column.Right) > Math.Max(left, column.Left)).ToList();
        if (overlapped.Count > 0)
        {
            return overlapped.Contains(byPosition) ? byPosition : overlapped[0];
        }

        double Distance(TableColumn column) => Math.Max(0, Math.Max(column.Left - right, left - column.Right));
        var nearest = columns.MinBy(Distance)!;
        return Distance(nearest) < Distance(byPosition) ? nearest : byPosition;
    }

    /// <summary>The column whose header words the extent overlaps most, or null when it lies under no header.</summary>
    private static TableColumn? UnderHeader(IReadOnlyList<TableColumn> columns, double left, double right)
    {
        TableColumn? best = null;
        var bestOverlap = 0d;
        foreach (var column in columns)
        {
            var overlap = Math.Min(right, column.Right) - Math.Max(left, column.Left);
            if (overlap > bestOverlap)
            {
                best = column;
                bestOverlap = overlap;
            }
        }

        return best;
    }

    private static bool HasDigits(LayoutLine line) => line.Words.Any(word => word.Text.Any(char.IsDigit));

    /// <summary>The columns defined by header <paramref name="tokens"/>, or null when they are not an acceptable header.</summary>
    private static List<TableColumn>? Columns(IReadOnlyList<HeaderToken> tokens, ColumnVocabulary vocabulary, Func<List<(List<TableColumnKind> Kinds, List<LayoutWord> Words)>, bool> accept)
    {
        var matches = vocabulary.Match(tokens.Select(token => token.Token).ToList(), tokens.Select(token => token.Group).ToList(), out var unmatched);
        if (unmatched > MaxUnmatchedHeaderTokens || matches.Count == 0)
        {
            return null;
        }

        var parts = new List<(List<TableColumnKind> Kinds, List<LayoutWord> Words)>();
        var previousEnd = -1;
        foreach (var (kind, start, end) in matches)
        {
            var words = tokens.Skip(start).Take(end - start).Select(token => token.Word).Distinct().ToList();
            var joined = parts.Count > 0 && (tokens[start].JoinedToPrevious || (tokens[start].Stack >= 0 && start == previousEnd && tokens[start].Stack == tokens[previousEnd - 1].Stack));
            if (joined)
            {
                parts[^1].Kinds.Add(kind);
                parts[^1].Words.AddRange(words.Where(word => !parts[^1].Words.Contains(word)));
            }
            else
            {
                parts.Add(([kind], words));
            }

            previousEnd = end;
        }

        // "Item" is decided by the header's other columns (D4); without evidence it stays ambiguous.
        var item = LineItemColumnLabels.ResolveItem(parts.Select(part => (IReadOnlyList<TableColumnKind>)part.Kinds));
        foreach (var part in parts)
        {
            for (var index = 0; index < part.Kinds.Count; index++)
            {
                if (part.Kinds[index] == TableColumnKind.Item)
                {
                    part.Kinds[index] = item;
                }
            }
        }

        return accept(parts) ? BuildColumns(parts) : null;
    }

    /// <summary>Columns left to right; each spans its words, boundaries are the midpoints between neighbours.</summary>
    private static List<TableColumn> BuildColumns(IEnumerable<(List<TableColumnKind> Kinds, List<LayoutWord> Words)> parts)
    {
        var ordered = parts.OrderBy(part => part.Words.Min(word => word.Left)).ToList();
        var columns = new List<TableColumn>(ordered.Count);
        for (var index = 0; index < ordered.Count; index++)
        {
            var left = ordered[index].Words.Min(word => word.Left);
            var right = ordered[index].Words.Max(word => word.Right);
            var lower = index == 0 ? double.NegativeInfinity : (ordered[index - 1].Words.Max(word => word.Right) + left) / 2;
            var upper = index == ordered.Count - 1 ? double.PositiveInfinity : (right + ordered[index + 1].Words.Min(word => word.Left)) / 2;
            columns.Add(new TableColumn(index, ordered[index].Kinds, ordered[index].Words, lower, upper));
        }

        return columns;
    }

    private static bool AcceptMain(List<(List<TableColumnKind> Kinds, List<LayoutWord> Words)> parts) =>
        parts.Count >= 3
        && parts.Any(part => part.Kinds.Any(LineItemColumnLabels.IsIdentifying))
        && parts.Any(part => part.Kinds.Any(LineItemColumnLabels.IsQuantityOrAmount));

    /// <summary>A two-column header ("QTY | ITEM DESCRIPTION"): a quantity and an identifying column.</summary>
    private static bool AcceptShort(List<(List<TableColumnKind> Kinds, List<LayoutWord> Words)> parts) =>
        parts.Count == 2
        && parts.Any(part => part.Kinds.Any(LineItemColumnLabels.IsIdentifying))
        && parts.Any(part => part.Kinds.Contains(TableColumnKind.Quantity));

    /// <summary>Lines below a short header that are inspected for unlabelled amount columns.</summary>
    private const int InferenceLookaheadLines = 40;

    /// <summary>
    /// A short header ("QTY | ITEM DESCRIPTION") whose price and amount columns carry no header: the columns of the
    /// header plus two inferred columns, or null. The rows below must end in two right-aligned numbers right of the
    /// header, a and b, with quantity × a = b (to the cent) in every such row; then a is the unit price and b the line
    /// amount. Any contradiction leaves the table undetected, as before.
    /// </summary>
    private static List<TableColumn>? InferAmountColumns(IReadOnlyList<LayoutLine> lines, int index)
    {
        var header = lines[index];
        if (Columns(Tokens(header), LineItemColumnLabels.Main, AcceptShort) is not { } columns)
        {
            return null;
        }

        var height = header.Height;
        var quantityColumn = columns.Single(column => column.Has(TableColumnKind.Quantity));
        var headerRight = columns.Max(column => column.Right);
        var rows = new List<(LayoutWord Price, LayoutWord Amount)>();
        var previousBottom = header.Bottom;
        for (var next = index + 1; next < lines.Count && next <= index + InferenceLookaheadLines; next++)
        {
            var line = lines[next];
            if (previousBottom - line.Top > EndGapLineHeights * height)
            {
                break;
            }

            previousBottom = line.Bottom;
            var words = line.Words.Where(word => !IsRuleGlyph(word.Text)).ToList();
            if (words.Count < 3 || !IsNumber(words[^1].Text) || !IsNumber(words[^2].Text)
                || words[^2].Left <= headerRight + SegmentGapLineHeights * height)
            {
                continue;
            }

            var quantityWord = words.FirstOrDefault(word => IsNumber(word.Text) && word.Right < words[^2].Left
                && TextColumn(columns, word.Left, word.Right) == quantityColumn);
            if (quantityWord is null)
            {
                continue;
            }

            if (Single(quantityWord.Text) is not { } quantity || Single(words[^2].Text) is not { } price || Single(words[^1].Text) is not { } amount
                || Math.Abs((quantity * price) - amount) > 0.01m)
            {
                return null; // a row contradicts qty × price = amount: no inference
            }

            rows.Add((words[^2], words[^1]));
        }

        bool Aligned(Func<(LayoutWord Price, LayoutWord Amount), LayoutWord> select) =>
            rows.Max(row => select(row).Right) - rows.Min(row => select(row).Right) <= 1.5 * height;
        if (rows.Count == 0 || !Aligned(row => row.Price) || !Aligned(row => row.Amount))
        {
            return null;
        }

        return BuildColumns(
            columns.Select(column => (column.Kinds.ToList(), column.HeaderWords.ToList()))
                .Append(([TableColumnKind.UnitPrice], [rows[0].Price]))
                .Append(([TableColumnKind.LineAmount], [rows[0].Amount])));

        static decimal? Single(string text) => Header.HeaderValueParsers.Amounts(text, out _) is [var value] ? value : null;
    }

    private static bool AcceptRelease(List<(List<TableColumnKind> Kinds, List<LayoutWord> Words)> parts) =>
        parts.Count >= 2
        && parts.Any(part => part.Kinds.Contains(TableColumnKind.ReleaseNumber))
        && parts.Any(part => part.Kinds.Any(kind => kind is TableColumnKind.ReleaseDueDate or TableColumnKind.ReleaseQuantity));

    /// <summary>
    /// Header tokens of one line: words split at "/" (the parts after a "/" are joined to the previous part), grouped
    /// at wide gaps so that no phrase spans two separate header words.
    /// </summary>
    private static List<HeaderToken> Tokens(LayoutLine line)
    {
        var tokens = new List<HeaderToken>();
        var group = 0;
        LayoutWord? previous = null;
        foreach (var word in line.Words.Where(word => !IsRuleGlyph(word.Text)))
        {
            if (previous is not null && word.Left - previous.Right > SegmentGapLineHeights * line.Height)
            {
                group++;
            }

            AddTokens(tokens, word, group, stack: -1);
            previous = word;
        }

        return tokens;
    }

    private static void AddTokens(List<HeaderToken> tokens, LayoutWord word, int group, int stack)
    {
        var parts = word.Text.Split('/');
        for (var index = 0; index < parts.Length; index++)
        {
            var token = HeaderLayout.Normalize(parts[index]);
            if (token.Length > 0)
            {
                tokens.Add(new HeaderToken(token, word, index > 0, group, stack));
            }
        }
    }

    /// <summary>
    /// Tokens of a wrapped header: each word of the first line starts a stack; each word of the second line joins the
    /// stack it overlaps most (or starts its own). Stacks are read left to right, top line first.
    /// </summary>
    private static List<HeaderToken> StackedTokens(LayoutLine top, LayoutLine bottom)
    {
        var stacks = top.Words.Where(word => !IsRuleGlyph(word.Text)).Select(word => new List<LayoutWord> { word }).ToList();
        foreach (var word in bottom.Words.Where(word => !IsRuleGlyph(word.Text)))
        {
            var best = stacks
                .Select(stack => (Stack: stack, Overlap: Math.Min(word.Right, stack[0].Right) - Math.Max(word.Left, stack[0].Left)))
                .Where(item => item.Overlap > 0 && top.Words.Contains(item.Stack[0]))
                .OrderByDescending(item => item.Overlap)
                .Select(item => item.Stack)
                .FirstOrDefault();
            if (best is null)
            {
                stacks.Add([word]);
            }
            else
            {
                best.Add(word);
            }
        }

        var tokens = new List<HeaderToken>();
        var group = 0;
        List<LayoutWord>? previous = null;
        var ordered = stacks.OrderBy(stack => stack.Min(word => word.Left)).ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            var stack = ordered[index];
            if (previous is not null && stack.Min(word => word.Left) - previous.Max(word => word.Right) > SegmentGapLineHeights * top.Height)
            {
                group++;
            }

            foreach (var word in stack)
            {
                AddTokens(tokens, word, group, index);
            }

            previous = stack;
        }

        return tokens;
    }

    private static bool IsTotals(LayoutLine line, IReadOnlyList<TableColumn> columns)
    {
        foreach (var match in HeaderLabels.Find(line))
        {
            if (match.Label is not (HeaderLabel.Subtotal or HeaderLabel.DiscountAmount or HeaderLabel.TaxAmount
                or HeaderLabel.FreightAmount or HeaderLabel.OtherCharges or HeaderLabel.GrandTotal))
            {
                continue;
            }

            var followedByNumber = line.Words.Skip(match.End).Any(word => IsNumber(word.Text));
            var inIdentifyingColumn = ByPosition(columns, line.Words[match.Start].Left).Kinds.Any(LineItemColumnLabels.IsIdentifying);
            if ((match.HasColon || followedByNumber) && (!inIdentifyingColumn || (match.HasColon && followedByNumber)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSeparator(LayoutLine line)
    {
        var words = line.Words;
        return words.All(word => SeparatorToken().IsMatch(word.Text))
            || (words.Count >= 3 && Dash().IsMatch(words[0].Text) && Dash().IsMatch(words[^1].Text));
    }

    private static bool IsAnchor(TableHeader header, IReadOnlyList<TableCell> cells, bool inRelease)
    {
        if (cells.Count < 2)
        {
            return false;
        }

        var lineNumberColumn = header.Columns.FirstOrDefault(column => column.Has(TableColumnKind.LineNumber));
        if (lineNumberColumn is not null)
        {
            if (cells[0].Column == lineNumberColumn)
            {
                return cells[0].Words.Count == 1 && LineNumberToken().IsMatch(cells[0].Words[0].Text);
            }

            // Phase 6e: OCR often drops a lone line number ("1"). A line whose line-number column is empty (no word at
            // all in its bounds, so not merely merged into the next cell) still starts a row when it prints numbers
            // under at least two different quantity/amount headers (a continuation or a release line never does); its
            // line number stays absent, nothing is invented.
            return !inRelease
                && !cells.SelectMany(cell => cell.Words).Any(word => word.Left < lineNumberColumn.UpperBound)
                && cells
                .Where(cell => cell.Column.Kinds.Any(LineItemColumnLabels.IsQuantityOrAmount)
                    && cell.Words.Any(word => IsNumber(word.Text) && UnderHeader(header.Columns, word.Left, word.Right) == cell.Column))
                .Select(cell => cell.Column)
                .Distinct()
                .Count() >= 2;
        }

        return !inRelease
            && cells.Any(cell => cell.Column.Kinds.Any(LineItemColumnLabels.IsIdentifying))
            && cells.Any(cell => cell.Column.Kinds.Any(LineItemColumnLabels.IsQuantityOrAmount) && cell.Words.Any(word => IsNumber(word.Text)));
    }

    /// <summary>
    /// A release line whose release number is missing (Phase 6e: OCR drops a lone "1"): no release-number cell, and a
    /// number under the release-quantity header. A wrapped unit ("sqm") or a status ("Closed") never qualifies; the
    /// release number itself stays absent.
    /// </summary>
    private static bool IsReleaseWithoutNumber(IReadOnlyList<TableColumn> columns, IReadOnlyList<TableCell> cells) =>
        !cells.Any(cell => cell.Column.Has(TableColumnKind.ReleaseNumber))
        && cells.Any(cell => cell.Column.Has(TableColumnKind.ReleaseQuantity)
            && cell.Words.Any(word => IsNumber(word.Text) && UnderHeader(columns, word.Left, word.Right) == cell.Column));

    /// <summary>A line-number token: "1", "10", "0010", "10.1", "2-1".</summary>
    [GeneratedRegex(@"^\d{1,6}([.\-]\d{1,4})?$", RegexOptions.CultureInvariant)]
    private static partial Regex LineNumberToken();

    [GeneratedRegex(@"^[-_=*~–—]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SeparatorToken();

    [GeneratedRegex(@"^[-–—]$", RegexOptions.CultureInvariant)]
    private static partial Regex Dash();

    /// <param name="Token">The normalised token.</param>
    /// <param name="Word">The word it comes from.</param>
    /// <param name="JoinedToPrevious">Whether it follows a "/" inside the same word.</param>
    /// <param name="Group">Tokens of one group are not separated by a wide gap; phrases stay within a group.</param>
    /// <param name="Stack">The stack of a wrapped header, or -1 for a single-line header.</param>
    private sealed record HeaderToken(string Token, LayoutWord Word, bool JoinedToPrevious, int Group, int Stack);

    private sealed class RowBuilder(int index, TableHeader header)
    {
        public int Index { get; } = index;

        public TableHeader Header { get; } = header;

        public List<TableLine> Lines { get; } = [];

        public List<TableLine> Notes { get; } = [];

        public List<(TableLine Header, IReadOnlyList<TableColumn> Columns, List<TableLine> Lines)> Releases { get; } = [];

        public TableRow Build() => new(Index, Header, Lines, Notes, Releases.Select(release => new ReleaseBlock(release.Header, release.Columns, release.Lines)).ToList());
    }

    private sealed class Builder
    {
        private readonly List<TableHeader> _headers = [];
        private readonly List<TableLine> _lines = [];
        private readonly List<RowBuilder> _rows = [];
        private readonly List<TableSegment> _segments = [];
        private TableHeader? _current;
        private RowBuilder? _openRow;
        private State _state;

        /// <summary>The table ended by a page end or gap (not by totals), so it may continue on the next page.</summary>
        private bool _continuable;

        /// <summary>The open row's release block was still open when the table stopped on the previous page.</summary>
        private bool _resumeRelease;

        public void Page(IReadOnlyList<LayoutLine> lines)
        {
            TableHeader? segmentHeader = null;
            var withoutHeader = false;
            var headerlessResume = _continuable && _openRow is not null && _current is not null;
            var lastBottom = 0d;
            for (var index = 0; index < lines.Count; index++)
            {
                var line = lines[index];
                if (line.Words.All(word => IsRuleGlyph(word.Text)))
                {
                    continue; // a scanned grid line read as "|" glyphs only
                }

                if (TryHeader(lines, index, out var header))
                {
                    var isRepeat = _headers.Count > 0 && _headers[^1].Signature.SequenceEqual(header.Signature);
                    header = header with { IsRepeat = isRepeat };
                    _headers.Add(header);
                    _current = header;
                    foreach (var headerLine in header.Lines)
                    {
                        _lines.Add(new TableLine(line.PageNumber, headerLine, isRepeat ? TableLineKind.RepeatedHeader : TableLineKind.Header, [], null));
                    }

                    segmentHeader ??= header;
                    headerlessResume = false;
                    lastBottom = header.Lines[^1].Bottom;

                    // A release schedule interrupted by the page break continues after the repeated header (Phase 6e).
                    _state = _resumeRelease && _openRow is { Releases.Count: > 0 } ? State.InRelease : State.AfterHeader;
                    _resumeRelease = false;
                    index += header.Lines.Count - 1;
                    continue;
                }

                if (segmentHeader is null || _current is null)
                {
                    // A page without a repeated header continues the table only at a strong row start (Phase 6e).
                    if (!headerlessResume || _current is null || !IsStrongAnchor(_current, line))
                    {
                        continue; // outside the table on this page
                    }

                    segmentHeader = _current;
                    withoutHeader = true;
                    headerlessResume = false;
                    lastBottom = line.Top;
                    _state = State.AfterHeader;
                    foreach (var unattached in TextDirectlyAbove(lines, index, _current))
                    {
                        Add(unattached, TableLineKind.UnattachedContinuation, Assign(_current.Columns, unattached), null);
                    }
                }

                var cells = Assign(_current.Columns, line);
                var anchor = IsAnchor(_current, cells, _state == State.InRelease);

                if (!anchor && IsTotals(line, _current.Columns))
                {
                    var totals = Add(line, TableLineKind.Totals, cells, null);
                    _segments.Add(new TableSegment(line.PageNumber, segmentHeader, TableEndReason.Totals, totals, withoutHeader));
                    segmentHeader = null;
                    withoutHeader = false;
                    _openRow = null;
                    _continuable = false;
                    _resumeRelease = false;
                    continue;
                }

                if (lastBottom - line.Top > EndGapLineHeights * _current.LineHeight)
                {
                    _segments.Add(new TableSegment(line.PageNumber, segmentHeader, TableEndReason.Gap, null, withoutHeader));
                    segmentHeader = null;
                    withoutHeader = false;
                    _continuable = true;
                    _resumeRelease = _state == State.InRelease;
                    continue;
                }

                lastBottom = line.Bottom;

                if (_openRow is not null && !anchor && TryReleaseHeader(line, out var releaseColumns))
                {
                    var releaseHeader = Add(line, TableLineKind.ReleaseHeader, [], _openRow.Index);
                    _openRow.Releases.Add((releaseHeader, releaseColumns, []));
                    _state = State.InRelease;
                    continue;
                }

                if (anchor)
                {
                    _openRow = new RowBuilder(_rows.Count, _current);
                    _rows.Add(_openRow);
                    _openRow.Lines.Add(Add(line, TableLineKind.RowStart, cells, _openRow.Index));
                    _state = State.InRow;
                    continue;
                }

                if (IsSeparator(line))
                {
                    if (_openRow is null)
                    {
                        Add(line, TableLineKind.Unassigned, cells, null);
                    }
                    else
                    {
                        _openRow.Notes.Add(Add(line, TableLineKind.Separator, cells, _openRow.Index));
                    }

                    _state = State.AfterSeparator;
                    continue;
                }

                if (_openRow is null)
                {
                    Add(line, TableLineKind.Unassigned, cells, null);
                    continue;
                }

                switch (_state)
                {
                    case State.InRelease:
                        var release = _openRow.Releases[^1];
                        var releaseCells = Assign(release.Columns, line);
                        var startsRelease = (releaseCells[0].Column.Has(TableColumnKind.ReleaseNumber)
                                && releaseCells[0].Words.Count == 1 && LineNumberToken().IsMatch(releaseCells[0].Words[0].Text))
                            || IsReleaseWithoutNumber(release.Columns, releaseCells);
                        release.Lines.Add(Add(line, startsRelease ? TableLineKind.ReleaseRow : TableLineKind.ReleaseContinuation, releaseCells, _openRow.Index));
                        break;
                    case State.AfterSeparator:
                        _openRow.Notes.Add(Add(line, TableLineKind.Note, cells, _openRow.Index));
                        break;
                    default: // InRow, or AfterHeader with a row left open (continued after a page break or header)
                        _openRow.Lines.Add(Add(line, TableLineKind.Continuation, cells, _openRow.Index));
                        _state = State.InRow;
                        break;
                }
            }

            if (segmentHeader is not null)
            {
                _segments.Add(new TableSegment(lines.Count > 0 ? lines[0].PageNumber : segmentHeader.PageNumber, segmentHeader, TableEndReason.PageEnd, null, withoutHeader));
                _continuable = true;
                _resumeRelease = _state == State.InRelease;
            }
        }

        /// <summary>
        /// The block of text lines directly above the strong row at <paramref name="index"/> on a page without a repeated
        /// header (Phase 6f decision D2): consecutive lines at most <see cref="ContinuationGapLineHeights"/> line heights
        /// apart, each starting in an identifying text column (item/description, not the line-number column) and with no
        /// number under a quantity or amount header. Letterhead lines (further up, or starting in the line-number column
        /// like "1 of 2") end the block. Returned top to bottom.
        /// </summary>
        private static List<LayoutLine> TextDirectlyAbove(IReadOnlyList<LayoutLine> lines, int index, TableHeader header)
        {
            var block = new List<LayoutLine>();
            for (var above = index - 1; above >= 0; above--)
            {
                var line = lines[above];
                var below = lines[above + 1];
                if (line.Bottom - below.Top > ContinuationGapLineHeights * header.LineHeight || line.Words.All(word => IsRuleGlyph(word.Text)))
                {
                    break;
                }

                var cells = Assign(header.Columns, line);
                var startsInText = cells.Count > 0
                    && !cells[0].Column.Has(TableColumnKind.LineNumber)
                    && cells[0].Column.Kinds.Any(LineItemColumnLabels.IsIdentifying);
                var hasAmounts = cells.Any(cell => cell.Column.Kinds.Any(LineItemColumnLabels.IsQuantityOrAmount)
                    && cell.Words.Any(word => IsNumber(word.Text) && UnderHeader(header.Columns, word.Left, word.Right) == cell.Column));
                if (!startsInText || hasAmounts || IsTotals(line, header.Columns))
                {
                    break;
                }

                block.Insert(0, line);
            }

            return block;
        }

        /// <summary>
        /// A row start strong enough to continue a table on a page without a repeated header: a line-number token in the
        /// line-number column and a number lying under a quantity or amount column header (so letterhead and address
        /// lines never qualify).
        /// </summary>
        private static bool IsStrongAnchor(TableHeader header, LayoutLine line)
        {
            if (!header.Columns.Any(column => column.Has(TableColumnKind.LineNumber)))
            {
                return false;
            }

            var cells = Assign(header.Columns, line);
            return IsAnchor(header, cells, inRelease: false)
                && cells.Any(cell => cell.Column.Kinds.Any(LineItemColumnLabels.IsQuantityOrAmount)
                    && cell.Words.Any(word => IsNumber(word.Text) && UnderHeader(header.Columns, word.Left, word.Right) == cell.Column));
        }

        public LineItemTable? Build() =>
            _headers.Count == 0 ? null : new LineItemTable(_headers, _lines, _rows.Select(row => row.Build()).ToList(), _segments);

        private TableLine Add(LayoutLine line, TableLineKind kind, IReadOnlyList<TableCell> cells, int? rowIndex)
        {
            var tableLine = new TableLine(line.PageNumber, line, kind, cells, rowIndex);
            _lines.Add(tableLine);
            return tableLine;
        }

        private static bool TryHeader(IReadOnlyList<LayoutLine> lines, int index, out TableHeader header)
        {
            header = null!;
            var line = lines[index];
            if (HasDigits(line))
            {
                return false;
            }

            var single = Columns(Tokens(line), LineItemColumnLabels.Main, AcceptMain);
            List<TableColumn>? stacked = null;
            if (index + 1 < lines.Count)
            {
                var next = lines[index + 1];
                if (!HasDigits(next) && line.Bottom - next.Top <= WrappedHeaderGapLineHeights * line.Height)
                {
                    stacked = Columns(StackedTokens(line, next), LineItemColumnLabels.Main, AcceptMain);
                }
            }

            if (stacked is not null && stacked.Count > (single?.Count ?? 0))
            {
                header = new TableHeader(line.PageNumber, [line, lines[index + 1]], stacked, false);
                return true;
            }

            if (single is not null)
            {
                header = new TableHeader(line.PageNumber, [line], single, false);
                return true;
            }

            // Two labelled columns plus price/amount columns without a header, proven by qty × price = amount.
            if (InferAmountColumns(lines, index) is { } inferred)
            {
                header = new TableHeader(line.PageNumber, [line], inferred, false);
                return true;
            }

            return false;
        }

        private static bool TryReleaseHeader(LayoutLine line, out IReadOnlyList<TableColumn> columns)
        {
            columns = HasDigits(line) ? [] : Columns(Tokens(line), LineItemColumnLabels.Release, AcceptRelease) ?? [];
            return columns.Count > 0;
        }
    }
}
