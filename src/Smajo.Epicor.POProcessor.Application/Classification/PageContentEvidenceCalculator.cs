using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Application.Classification;

/// <summary>
/// Measures classification evidence on an extracted page. Areas use normalised (CropBox-clipped) boxes, so
/// content outside the visible page does not count and page size or rotation does not affect the ratios.
/// </summary>
public sealed class PageContentEvidenceCalculator
{
    public PageContentEvidence Calculate(ExtractedPage page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var visibleWords = page.Words.Where(word => word.IsVisible).ToList();
        var invisibleWords = page.Words.Where(word => !word.IsVisible).ToList();
        var visibleTextBoxes = visibleWords.Select(word => word.Normalized).OfType<NormalizedBoundingBox>().ToList();
        var imageBoxes = page.Graphics.Images.Select(image => image.Normalized).OfType<NormalizedBoundingBox>().ToList();

        return new PageContentEvidence(
            visibleWordCount: visibleWords.Count,
            visibleCharacterCount: CountMeaningfulCharacters(visibleWords),
            invisibleWordCount: invisibleWords.Count,
            invisibleCharacterCount: CountMeaningfulCharacters(invisibleWords),
            textCoverageRatio: CappedSum(visibleTextBoxes),
            textExtentRatio: Extent(visibleTextBoxes),
            imageCount: imageBoxes.Count,
            largestImageCoverageRatio: imageBoxes.Count == 0 ? 0 : Math.Min(1, imageBoxes.Max(box => box.Area)),
            totalImageCoverageRatio: CappedSum(imageBoxes),
            imagesInspected: page.Graphics.ImagesInspected,
            vectorPathCount: page.Graphics.VectorPathCount);
    }

    private static int CountMeaningfulCharacters(IEnumerable<ExtractedWord> words) =>
        words.Sum(word => word.Text.Count(char.IsLetterOrDigit));

    private static double CappedSum(IEnumerable<NormalizedBoundingBox> boxes) =>
        Math.Clamp(boxes.Sum(box => box.Area), 0, 1);

    private static double Extent(IReadOnlyList<NormalizedBoundingBox> boxes)
    {
        if (boxes.Count == 0)
        {
            return 0;
        }

        var width = boxes.Max(box => box.Right) - boxes.Min(box => box.X);
        var height = boxes.Max(box => box.Bottom) - boxes.Min(box => box.Y);
        return Math.Clamp(width * height, 0, 1);
    }
}
