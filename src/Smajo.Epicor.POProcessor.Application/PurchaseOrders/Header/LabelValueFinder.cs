using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>A label occurrence on a page, with the page's lines for locating its value.</summary>
internal sealed record LabelOccurrence(IReadOnlyList<LayoutLine> Lines, int LineIndex, LabelMatch Match)
{
    public LayoutLine Line => Lines[LineIndex];

    public int PageNumber => Line.PageNumber;

    public IReadOnlyList<LayoutWord> LabelWords => Line.Words.Skip(Match.Start).Take(Match.End - Match.Start).ToList();
}

/// <summary>Where a value was found relative to its label (part of the rule identifier).</summary>
internal enum ValuePosition
{
    /// <summary>On the label's line, to its right (including a value glued to the label: "Date:15.03.2026").</summary>
    Right,

    /// <summary>On the next line, below the label.</summary>
    Below,

    /// <summary>In the block of lines under a party/address label.</summary>
    Block,
}

/// <summary>A located value: the words that form it, in reading order.</summary>
internal sealed record LocatedValue(LabelOccurrence Occurrence, IReadOnlyList<LayoutWord> Words, ValuePosition Position, string? AttachedText = null)
{
    public int PageNumber => Occurrence.PageNumber;
}

/// <summary>
/// Layout rules shared by the header strategies: finding labels and the words that carry their values.
/// All distances are in multiples of the line height, so the rules work at any font size and for PDF text and OCR alike.
/// </summary>
internal static class LabelValueFinder
{
    /// <summary>Words of a multi-word value are separated by less than this many line heights.</summary>
    private const double WordGapLineHeights = 2.0;

    /// <summary>A value below its label starts within this many line heights of the label's left edge.</summary>
    private const double BelowAlignmentLineHeights = 1.5;

    /// <summary>The next line counts as "below" when its top is within this many line heights of the label line.</summary>
    private const double BelowDistanceLineHeights = 2.5;

    /// <summary>Consecutive block lines are at most this many line heights apart.</summary>
    private const double BlockLineGapLineHeights = 1.9;

    /// <summary>
    /// The first block line may sit further below its label (boxed forms leave padding under a box title such as
    /// "Vendor:"). Applies to the first line only; the lines of the block itself still follow
    /// <see cref="BlockLineGapLineHeights"/>.
    /// </summary>
    private const double FirstBlockLineGapLineHeights = 3.5;

    /// <summary>
    /// The first block line may be indented to the right of its label by up to this many line heights (it may also start
    /// up to <see cref="BelowAlignmentLineHeights"/> to the left). Later lines align with the label or with the first line.
    /// </summary>
    private const double FirstBlockLineIndentLineHeights = 4.0;

    private const int MaxBlockLines = 8;

    /// <summary>Every label on every page, in page and top-to-bottom order.</summary>
    public static IReadOnlyList<LabelOccurrence> FindLabels(PurchaseOrderExtractionContext context)
    {
        var occurrences = new List<LabelOccurrence>();
        foreach (var page in context.Pages)
        {
            var lines = HeaderLayout.Build(page);
            for (var index = 0; index < lines.Count; index++)
            {
                occurrences.AddRange(HeaderLabels.Find(lines[index]).Select(match => new LabelOccurrence(lines, index, match)));
            }
        }

        return occurrences;
    }

    /// <summary>
    /// The value of a single-line field: a value glued to the label, otherwise the words to the right of the label up to
    /// the next label on the line, otherwise the aligned words on the line below.
    /// </summary>
    public static LocatedValue? Locate(LabelOccurrence occurrence)
    {
        if (occurrence.Match.AttachedValue is { } attached)
        {
            return new LocatedValue(occurrence, [occurrence.Line.Words[occurrence.Match.End - 1]], ValuePosition.Right, attached);
        }

        var right = WordsUntilNextLabel(occurrence.Line, occurrence.Match.End);
        if (right.Count > 0)
        {
            return new LocatedValue(occurrence, right, ValuePosition.Right);
        }

        return Below(occurrence) is { Count: > 0 } below ? new LocatedValue(occurrence, below, ValuePosition.Below) : null;
    }

    /// <summary>
    /// The block of lines belonging to a party/address label: the rest of the label line (if any) and the following
    /// lines aligned with the block's left edge, until a vertical gap, another block or field label, or 8 lines.
    /// Only the words of the block's column are taken (side-by-side blocks stay separate).
    /// </summary>
    /// <remarks>
    /// When the value does not start on the label line, its first line may be further below the label
    /// (<see cref="FirstBlockLineGapLineHeights"/>) and indented to the right of it
    /// (<see cref="FirstBlockLineIndentLineHeights"/>), as in boxed ERP forms. Every later line must follow the stricter
    /// block rules, aligned with the label or with that first line.
    /// </remarks>
    public static IReadOnlyList<IReadOnlyList<LayoutWord>> Block(LabelOccurrence occurrence)
    {
        var lines = new List<IReadOnlyList<LayoutWord>>();
        var label = occurrence.LabelWords;
        var height = occurrence.Line.Height;

        var sameLine = Run(occurrence.Line.Words, occurrence.Match.End, height, stopAtLabels: true, occurrence.Line);
        double[] lefts = sameLine.Count > 0 ? [label[0].Left, sameLine[0].Left] : [label[0].Left];
        if (sameLine.Count > 0)
        {
            lines.Add(sameLine);
        }

        var previousBottom = occurrence.Line.Bottom;
        for (var index = occurrence.LineIndex + 1; index < occurrence.Lines.Count && lines.Count < MaxBlockLines; index++)
        {
            var line = occurrence.Lines[index];
            var firstLine = lines.Count == 0;
            var maximumGap = (firstLine ? FirstBlockLineGapLineHeights : BlockLineGapLineHeights) * height;
            if (previousBottom - line.Top > maximumGap)
            {
                break;
            }

            var start = firstLine
                ? FirstIndentedWord(line, label[0].Left, height)
                : lefts.Select(left => FirstAlignedWord(line, left, height)).Where(index => index >= 0).DefaultIfEmpty(-1).Min();
            if (start < 0)
            {
                continue; // nothing in this column on this line (other columns only)
            }

            if (HeaderLabels.MatchAt(line, start) is { } other && EndsBlock(other))
            {
                break;
            }

            var run = Run(line.Words, start, height, stopAtLabels: false, line);
            if (run.Count == 0)
            {
                break;
            }

            lines.Add(run);
            previousBottom = line.Bottom;
            if (firstLine)
            {
                lefts = [.. lefts, run[0].Left]; // later lines may align with the (indented) first line
            }
        }

        return lines;
    }

    /// <summary>
    /// The first word that starts in the first-line window of a block: from <see cref="BelowAlignmentLineHeights"/> left
    /// of the label to <see cref="FirstBlockLineIndentLineHeights"/> right of it.
    /// </summary>
    private static int FirstIndentedWord(LayoutLine line, double labelLeft, double height)
    {
        for (var index = 0; index < line.Words.Count; index++)
        {
            var offset = line.Words[index].Left - labelLeft;
            if (offset >= -BelowAlignmentLineHeights * height && offset <= FirstBlockLineIndentLineHeights * height)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>
    /// Whether the label starts a column of its line: it is the first word, or a wide gap (more than
    /// <see cref="WordGapLineHeights"/> line heights) separates it from the previous word. Side-by-side blocks such as
    /// "VENDOR … SHIP TO" print their second label this way; running text ("please ship to us") never does.
    /// </summary>
    public static bool StartsColumn(LabelOccurrence occurrence)
    {
        if (occurrence.Match.Start == 0)
        {
            return true;
        }

        var previous = occurrence.Line.Words[occurrence.Match.Start - 1];
        return occurrence.LabelWords[0].Left - previous.Right > WordGapLineHeights * occurrence.Line.Height;
    }

    private static bool EndsBlock(LabelMatch match) =>
        match.Label != HeaderLabel.Ignored && !HeaderLabels.IsContactLabel(match.Label) && (HeaderLabels.IsBlockLabel(match.Label) || match.HasColon);

    private static List<LayoutWord> WordsUntilNextLabel(LayoutLine line, int start)
    {
        var words = new List<LayoutWord>();
        for (var index = start; index < line.Words.Count; index++)
        {
            if (HeaderLabels.MatchAt(line, index) is { Label: not HeaderLabel.Ignored })
            {
                break;
            }

            words.Add(line.Words[index]);
        }

        return words;
    }

    private static List<LayoutWord> Below(LabelOccurrence occurrence)
    {
        var height = occurrence.Line.Height;
        var label = occurrence.LabelWords;
        var next = occurrence.LineIndex + 1;
        if (next >= occurrence.Lines.Count || occurrence.Line.Bottom - occurrence.Lines[next].Top > BelowDistanceLineHeights * height)
        {
            return [];
        }

        var line = occurrence.Lines[next];
        var start = FirstAlignedWord(line, label[0].Left, height);
        if (start < 0 || HeaderLabels.MatchAt(line, start) is { Label: not HeaderLabel.Ignored })
        {
            return [];
        }

        return Run(line.Words, start, height, stopAtLabels: true, line);
    }

    private static int FirstAlignedWord(LayoutLine line, double left, double height)
    {
        for (var index = 0; index < line.Words.Count; index++)
        {
            if (Math.Abs(line.Words[index].Left - left) <= BelowAlignmentLineHeights * height)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>Consecutive words from <paramref name="start"/> whose gaps stay below the word-gap limit.</summary>
    private static List<LayoutWord> Run(IReadOnlyList<LayoutWord> words, int start, double height, bool stopAtLabels, LayoutLine line)
    {
        var run = new List<LayoutWord>();
        for (var index = start; index < words.Count; index++)
        {
            if (run.Count > 0 && words[index].Left - run[^1].Right > WordGapLineHeights * height)
            {
                break;
            }

            if (stopAtLabels && HeaderLabels.MatchAt(line, index) is { Label: not HeaderLabel.Ignored })
            {
                break;
            }

            run.Add(words[index]);
        }

        return run;
    }
}

/// <summary>Creates candidates whose evidence references the actual words that produced them.</summary>
internal static class HeaderCandidates
{
    /// <summary>
    /// A candidate for <paramref name="field"/> with one evidence record built by
    /// <see cref="PurchaseOrderExtractionContext.CreateEvidence"/> from <paramref name="words"/> (page, word indices,
    /// boxes, origin, OCR confidence, rule id, document id, time). Extraction confidence is not estimated (null).
    /// </summary>
    public static FieldCandidate Create(
        PurchaseOrderExtractionContext context,
        FieldPath field,
        FieldValue value,
        int pageNumber,
        IReadOnlyList<LayoutWord> words,
        ExtractionStrategyId rule,
        string rawText)
    {
        var indexes = words.Select(word => word.Index).Distinct().ToList();
        var evidence = context.CreateEvidence(pageNumber, indexes, rule);
        return new FieldCandidate(CandidateId.New(), field, value, [evidence], rule, confidence: null, rawText: rawText);
    }

    /// <summary>Rule identifier "{strategy}.{position}", for example <c>header.dates.right</c>.</summary>
    public static ExtractionStrategyId Rule(ExtractionStrategyId strategy, ValuePosition position) =>
        new($"{strategy.Value}.{position.ToString().ToLowerInvariant()}");

    public static string Join(IEnumerable<LayoutWord> words) => string.Join(' ', words.Select(word => word.Text));
}
