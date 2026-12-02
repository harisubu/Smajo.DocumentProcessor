using System.Text;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Documents;

/// <summary>
/// Initial reading-order strategy: groups words into horizontal lines by vertical overlap, orders lines
/// top-to-bottom and words left-to-right within a line.
/// </summary>
/// <remarks>
/// Designed for single-orientation, left-to-right documents. Multi-column layouts and tables are not
/// reconstructed; words at the same height in different columns end up on the same line, separated by a
/// tab when the horizontal gap is large. Coordinates are not modified.
/// </remarks>
public sealed class LineBasedReadingOrderStrategy : IReadingOrderStrategy
{
    /// <summary>
    /// A word joins a line when its vertical overlap with the line is at least this fraction of the smaller
    /// of the two heights. 0.5 tolerates mixed font sizes on one baseline without merging adjacent lines.
    /// </summary>
    public const double MinimumVerticalOverlapRatio = 0.5;

    /// <summary>
    /// A horizontal gap wider than this multiple of the line height is rendered as a tab instead of a space,
    /// preserving a hint of column boundaries in the plain text.
    /// </summary>
    public const double ColumnGapToLineHeightRatio = 2.0;

    private const char WordSeparator = ' ';
    private const char ColumnSeparator = '\t';
    private const char LineSeparator = '\n';

    /// <inheritdoc />
    public ReadingOrderResult Arrange(IReadOnlyList<ExtractedWord> words)
    {
        ArgumentNullException.ThrowIfNull(words);

        if (words.Count == 0)
        {
            return new ReadingOrderResult([], string.Empty);
        }

        var lines = GroupIntoLines(words);
        var orderedWords = new List<ExtractedWord>(words.Count);
        var text = new StringBuilder();

        foreach (var line in lines)
        {
            if (text.Length > 0)
            {
                text.Append(LineSeparator);
            }

            line.Words.Sort(static (left, right) => left.X.CompareTo(right.X));
            AppendLine(text, line);
            orderedWords.AddRange(line.Words);
        }

        return new ReadingOrderResult(orderedWords, text.ToString());
    }

    private static List<TextLine> GroupIntoLines(IReadOnlyList<ExtractedWord> words)
    {
        // Sorting by top edge (descending, because PDF Y grows upwards) means lines are created top-to-bottom.
        var sorted = words.OrderByDescending(word => word.Top).ThenBy(word => word.X);
        var lines = new List<TextLine>();

        foreach (var word in sorted)
        {
            var line = FindLine(lines, word);
            if (line is null)
            {
                lines.Add(new TextLine(word));
            }
            else
            {
                line.Add(word);
            }
        }

        return lines;
    }

    private static TextLine? FindLine(List<TextLine> lines, ExtractedWord word)
    {
        // The most recent lines are the most likely match, so search backwards.
        for (var index = lines.Count - 1; index >= 0; index--)
        {
            if (lines[index].Accepts(word))
            {
                return lines[index];
            }
        }

        return null;
    }

    private static void AppendLine(StringBuilder text, TextLine line)
    {
        var columnGap = line.Height * ColumnGapToLineHeightRatio;
        ExtractedWord? previous = null;

        foreach (var word in line.Words)
        {
            if (previous is not null)
            {
                var gap = word.X - previous.Right;
                text.Append(line.Height > 0 && gap > columnGap ? ColumnSeparator : WordSeparator);
            }

            text.Append(word.Text);
            previous = word;
        }
    }

    private sealed class TextLine
    {
        public TextLine(ExtractedWord firstWord)
        {
            Words = [firstWord];
            Bottom = firstWord.Y;
            Top = firstWord.Top;
        }

        public List<ExtractedWord> Words { get; }

        public double Bottom { get; private set; }

        public double Top { get; private set; }

        public double Height => Top - Bottom;

        public bool Accepts(ExtractedWord word)
        {
            var overlap = Math.Min(Top, word.Top) - Math.Max(Bottom, word.Y);
            var smallerHeight = Math.Min(Height, word.Height);
            return overlap >= 0 && overlap >= smallerHeight * MinimumVerticalOverlapRatio;
        }

        public void Add(ExtractedWord word)
        {
            Words.Add(word);
            Bottom = Math.Min(Bottom, word.Y);
            Top = Math.Max(Top, word.Top);
        }
    }
}
