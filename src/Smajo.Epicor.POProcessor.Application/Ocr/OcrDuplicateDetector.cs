using System.Globalization;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Application.Ocr;

/// <summary>Result of removing OCR words that repeat existing PDF text.</summary>
/// <param name="Kept">OCR words to add to the page.</param>
/// <param name="DuplicateCount">OCR words dropped as duplicates.</param>
public sealed record DuplicateFilterResult(IReadOnlyList<ExtractedWord> Kept, int DuplicateCount);

/// <summary>
/// Conservative duplicate detection between OCR words and the PDF-text words of the same page.
/// </summary>
/// <remarks>
/// <para>
/// An OCR word is dropped only when it is at the <b>same position</b> as PDF text <b>and</b> says the same thing.
/// Position is compared on normalised boxes; text on a comparison key (lower case, letters and digits only, so
/// punctuation and case differences do not matter) using similarity = 1 − Levenshtein distance / longer length.
/// </para>
/// <list type="number">
/// <item>One to one: overlap (intersection / smaller area) ≥ the overlap ratio and similarity ≥ the similarity threshold.</item>
/// <item>
/// One OCR word covering several PDF words (OCR merged "PO:" and "123"): every PDF word lying mostly inside the OCR
/// box is concatenated left to right and compared with the OCR word.
/// </item>
/// <item>OCR fragment of one PDF word (OCR split it): the OCR box lies mostly inside the PDF box and its key is part of the PDF key.</item>
/// </list>
/// <para>
/// Digits must always match exactly (see <see cref="SameDigits"/>); the similarity tolerance only absorbs letter errors.
/// Identical values at different positions never overlap and are therefore always kept (two "100"s in different rows).
/// Overlapping words with different text are both kept (digital text printed over different scanned content). When
/// in doubt the word is kept: losing content is worse than a duplicate.
/// </para>
/// <para>
/// Limitations: no layout analysis; heavily misrecognised OCR text (similarity below the threshold) at the position of
/// PDF text is kept as a duplicate-looking word; boxes that disagree by more than the overlap ratio are not matched.
/// </para>
/// </remarks>
public sealed class OcrDuplicateDetector
{
    private readonly OcrProcessingOptions _options;

    public OcrDuplicateDetector(IOptions<OcrProcessingOptions> options)
    {
        _options = options.Value;
    }

    /// <summary>Returns the OCR words that are not duplicates of <paramref name="pdfWords"/>.</summary>
    public DuplicateFilterResult Filter(IReadOnlyList<ExtractedWord> pdfWords, IReadOnlyList<ExtractedWord> ocrWords)
    {
        ArgumentNullException.ThrowIfNull(pdfWords);
        ArgumentNullException.ThrowIfNull(ocrWords);

        if (pdfWords.Count == 0)
        {
            return new DuplicateFilterResult(ocrWords, 0);
        }

        var candidates = pdfWords
            .Where(word => word.Normalized is { Area: > 0 })
            .Select(word => new Candidate(word.Normalized!, Key(word.Text), word.Text))
            .ToList();

        var kept = new List<ExtractedWord>(ocrWords.Count);
        foreach (var word in ocrWords)
        {
            if (!IsDuplicate(word, candidates))
            {
                kept.Add(word);
            }
        }

        return new DuplicateFilterResult(kept, ocrWords.Count - kept.Count);
    }

    private bool IsDuplicate(ExtractedWord ocrWord, List<Candidate> candidates)
    {
        if (ocrWord.Normalized is not { Area: > 0 } box)
        {
            return false;
        }

        var key = Key(ocrWord.Text);
        var inside = new List<Candidate>();

        foreach (var candidate in candidates)
        {
            var intersection = IntersectionArea(box, candidate.Box);
            if (intersection <= 0)
            {
                continue;
            }

            // Rule 1: same word at the same place.
            if (intersection / Math.Min(box.Area, candidate.Box.Area) >= _options.DuplicateMinimumOverlapRatio
                && AreSimilar(key, ocrWord.Text, candidate.Key, candidate.Text))
            {
                return true;
            }

            // Rule 3: the OCR word is a fragment of the PDF word.
            if (key.Length > 0 && intersection / box.Area >= _options.DuplicateMinimumOverlapRatio
                && candidate.Key.Contains(key, StringComparison.Ordinal))
            {
                return true;
            }

            if (intersection / candidate.Box.Area >= _options.DuplicateMinimumOverlapRatio)
            {
                inside.Add(candidate);
            }
        }

        // Rule 2: the OCR word spans several PDF words.
        if (inside.Count >= 2 && key.Length > 0)
        {
            var combined = string.Concat(inside.OrderBy(candidate => candidate.Box.X).Select(candidate => candidate.Key));
            return SameDigits(key, combined) && Similarity(key, combined) >= _options.DuplicateMinimumTextSimilarity;
        }

        return false;
    }

    private bool AreSimilar(string key, string text, string otherKey, string otherText)
    {
        if (key.Length == 0 || otherKey.Length == 0)
        {
            // Punctuation-only words: require an exact (case-insensitive) match.
            return string.Equals(text.Trim(), otherText.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return SameDigits(key, otherKey) && Similarity(key, otherKey) >= _options.DuplicateMinimumTextSimilarity;
    }

    /// <summary>
    /// Numbers must match exactly: quantities, prices, dates and PO numbers that differ by a single digit are different
    /// values, so the similarity tolerance applies to letters only. A misread digit therefore keeps the OCR word
    /// (a visible extra word) rather than risking the loss of a value that really differs.
    /// </summary>
    private static bool SameDigits(string key, string otherKey) =>
        key.Where(char.IsDigit).SequenceEqual(otherKey.Where(char.IsDigit));

    /// <summary>Comparison key: lower-case letters and digits only.</summary>
    internal static string Key(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit)).ToLower(CultureInfo.InvariantCulture);

    /// <summary>1 − Levenshtein distance / longer length; 1 for identical strings.</summary>
    internal static double Similarity(string left, string right)
    {
        if (left.Length == 0 && right.Length == 0)
        {
            return 1;
        }

        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var column = 0; column <= right.Length; column++)
        {
            previous[column] = column;
        }

        for (var row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                var cost = left[row - 1] == right[column - 1] ? 0 : 1;
                current[column] = Math.Min(Math.Min(current[column - 1] + 1, previous[column] + 1), previous[column - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return 1d - ((double)previous[right.Length] / Math.Max(left.Length, right.Length));
    }

    private static double IntersectionArea(NormalizedBoundingBox a, NormalizedBoundingBox b)
    {
        var width = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        var height = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        return width > 0 && height > 0 ? width * height : 0;
    }

    private sealed record Candidate(NormalizedBoundingBox Box, string Key, string Text);
}
