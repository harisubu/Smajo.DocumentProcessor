namespace Smajo.Epicor.POProcessor.Infrastructure.Pdf;

/// <summary>
/// Repairs the text of a PdfPig word whose letters were chained out of visual order when the word is made of
/// <b>separately drawn, touching text runs</b>.
/// </summary>
/// <remarks>
/// <para>
/// Observed on Epicor purchase orders (PdfPig 0.1.16, <c>NearestNeighbourWordExtractor</c>): the Order Qty cell
/// draws the unit run "EA" first and the right-aligned quantity run "16.00" later, ending exactly where "EA" begins
/// (no gap). PdfPig correctly merges the touching runs into one word, but builds its text in the order it walks the
/// letters, starting from the first-drawn letter "E", then the neighbours to its left (0, 0, ., 6, 1), then "A". The
/// word text becomes "E00.61A" although every letter's position is correct; the page shows "16.00EA".
/// </para>
/// <para>
/// The correction applies only when <b>all</b> of the following hold, and otherwise leaves PdfPig's text unchanged:
/// </para>
/// <list type="number">
/// <item>PdfPig's letter order contradicts the letters' positions (a letter starts left of its predecessor). Words
/// whose letters already run left to right, which is every normal word, are never touched.</item>
/// <item>The word consists of at least two text runs (PdfPig text sequences).</item>
/// <item>All letters are horizontal and share one baseline.</item>
/// <item>Within each run, the letters in drawing (content-stream) order run strictly left to right, so the run's own
/// text order is known and preserved; right-to-left or reordered runs are left alone.</item>
/// <item>The runs do not overlap horizontally, so their left-to-right order is unambiguous.</item>
/// </list>
/// <para>
/// The corrected text is the runs from left to right, each in its own drawing order. Letters are never reordered
/// within a run, and the word's box and letters are unchanged.
/// </para>
/// </remarks>
internal static class WordRunOrder
{
    /// <summary>A letter "precedes" another when it starts more than this far (points) to its left.</summary>
    private const double OrderTolerance = 0.01;

    /// <summary>Letters of one line share their baseline within this many points.</summary>
    private const double BaselineTolerance = 0.5;

    /// <summary>Touching runs may overlap by at most this many points (glyph-advance rounding).</summary>
    private const double OverlapTolerance = 0.5;

    /// <summary>The corrected text, or <see langword="null"/> when the word's text must stay as PdfPig built it.</summary>
    /// <param name="letters">The word's letters in PdfPig's order.</param>
    public static string? Correct(IReadOnlyList<RunLetter> letters)
    {
        ArgumentNullException.ThrowIfNull(letters);

        if (letters.Count < 2 || !ContradictsPositions(letters) || letters.Any(letter => !letter.IsHorizontal))
        {
            return null;
        }

        var baseline = letters[0].Baseline;
        if (letters.Any(letter => Math.Abs(letter.Baseline - baseline) > BaselineTolerance))
        {
            return null;
        }

        var runs = letters
            .GroupBy(letter => letter.Run)
            .Select(run => run.OrderBy(letter => letter.ContentIndex).ToList())
            .OrderBy(run => run[0].Start)
            .ToList();

        if (runs.Count < 2 || runs.Any(run => !StrictlyLeftToRight(run)))
        {
            return null;
        }

        for (var index = 1; index < runs.Count; index++)
        {
            if (runs[index][0].Start < runs[index - 1][^1].End - OverlapTolerance)
            {
                return null;
            }
        }

        return string.Concat(runs.SelectMany(run => run).Select(letter => letter.Value));
    }

    private static bool ContradictsPositions(IReadOnlyList<RunLetter> letters)
    {
        for (var index = 1; index < letters.Count; index++)
        {
            if (letters[index].Start < letters[index - 1].Start - OrderTolerance)
            {
                return true;
            }
        }

        return false;
    }

    private static bool StrictlyLeftToRight(List<RunLetter> run)
    {
        for (var index = 1; index < run.Count; index++)
        {
            if (run[index].Start <= run[index - 1].Start)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>The properties of a PdfPig letter that <see cref="WordRunOrder"/> needs (library-independent, for tests).</summary>
/// <param name="Value">The letter's text.</param>
/// <param name="Start">Baseline start X (points).</param>
/// <param name="End">Baseline end X (points).</param>
/// <param name="Baseline">Baseline Y (points).</param>
/// <param name="IsHorizontal">Whether the letter is upright horizontal text.</param>
/// <param name="Run">The text run (PdfPig text sequence) the letter was drawn in.</param>
/// <param name="ContentIndex">The letter's position in the page's drawing (content-stream) order.</param>
internal readonly record struct RunLetter(string Value, double Start, double End, double Baseline, bool IsHorizontal, int Run, int ContentIndex);
