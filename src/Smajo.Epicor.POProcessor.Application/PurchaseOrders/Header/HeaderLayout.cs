using System.Globalization;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>A word of a page with its index in <see cref="ExtractedPage.Words"/> (the evidence reference) and its match token.</summary>
/// <param name="Index">Index into the page's word list; used for <c>FieldEvidence</c> word references.</param>
/// <param name="Word">The extracted word (PDF text or OCR; same coordinate space).</param>
/// <param name="Token">Lower-case text without ':' and '.', used for label matching.</param>
internal sealed record LayoutWord(int Index, ExtractedWord Word, string Token)
{
    public double Left => Word.X;

    public double Right => Word.Right;

    public double Top => Word.Top;

    public double Bottom => Word.Y;

    public string Text => Word.Text;
}

/// <summary>Words that share a text line, left to right. Coordinates are visible-page points (Y up).</summary>
internal sealed class LayoutLine
{
    public LayoutLine(int pageNumber, IReadOnlyList<LayoutWord> words)
    {
        PageNumber = pageNumber;
        Words = words;
        Top = words.Max(word => word.Top);
        Bottom = words.Min(word => word.Bottom);
        var heights = words.Select(word => word.Word.Height).Order().ToList();
        Height = Math.Max(heights[heights.Count / 2], 1);
    }

    public int PageNumber { get; }

    public IReadOnlyList<LayoutWord> Words { get; }

    public double Top { get; }

    public double Bottom { get; }

    /// <summary>Median word height (points), the unit for gap and distance tolerances.</summary>
    public double Height { get; }

    public double Left => Words[0].Left;
}

/// <summary>
/// Groups the words of a page into text lines using their box positions. Works identically for PDF-text and OCR
/// words, because both are expressed in visible-page points (Phase 2/3 coordinate conventions).
/// </summary>
internal static class HeaderLayout
{
    /// <summary>A word joins a line when it overlaps the line vertically by at least half of the smaller height.</summary>
    private const double MinimumVerticalOverlap = 0.5;

    public static IReadOnlyList<LayoutLine> Build(ExtractedPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var words = page.Words
            .Select((word, index) => new LayoutWord(index, word, Normalize(word.Text)))
            .Where(word => word.Token.Length > 0 || word.Text.Trim().Length > 0)
            .OrderByDescending(word => word.Top)
            .ThenBy(word => word.Left)
            .ToList();

        var groups = new List<List<LayoutWord>>();
        foreach (var word in words)
        {
            var line = groups.LastOrDefault(group => Overlaps(group, word));
            if (line is null)
            {
                groups.Add([word]);
            }
            else
            {
                line.Add(word);
            }
        }

        return groups
            .Select(group => new LayoutLine(page.PageNumber, group.OrderBy(word => word.Left).ToList()))
            .OrderByDescending(line => line.Top)
            .ToList();
    }

    /// <summary>Lower-case invariant, without ':' and '.' (so "No.", "P.O." and "Date:" match "no", "po", "date").</summary>
    public static string Normalize(string text) =>
        new string(text.Where(character => character is not (':' or '.')).ToArray()).Trim().ToLower(CultureInfo.InvariantCulture);

    private static bool Overlaps(List<LayoutWord> line, LayoutWord word)
    {
        var top = line.Max(item => item.Top);
        var bottom = line.Min(item => item.Bottom);
        var overlap = Math.Min(top, word.Top) - Math.Max(bottom, word.Bottom);
        var smaller = Math.Min(top - bottom, word.Top - word.Bottom);
        return overlap > 0 && overlap >= smaller * MinimumVerticalOverlap;
    }
}
