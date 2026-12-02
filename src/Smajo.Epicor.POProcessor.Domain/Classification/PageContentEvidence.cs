using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Classification;

/// <summary>
/// Measurable signals that a page classification is based on. All ratios are fractions (0..1) of the
/// visible page area, measured on normalised (CropBox-clipped) boxes.
/// </summary>
public sealed record PageContentEvidence
{
    public PageContentEvidence(
        int visibleWordCount,
        int visibleCharacterCount,
        int invisibleWordCount,
        int invisibleCharacterCount,
        double textCoverageRatio,
        double textExtentRatio,
        int imageCount,
        double largestImageCoverageRatio,
        double totalImageCoverageRatio,
        bool imagesInspected,
        int? vectorPathCount)
    {
        if (visibleWordCount < 0 || visibleCharacterCount < 0 || invisibleWordCount < 0 || invisibleCharacterCount < 0
            || imageCount < 0 || vectorPathCount < 0)
        {
            throw new DomainException("Evidence counts must not be negative.");
        }

        EnsureRatio(textCoverageRatio);
        EnsureRatio(textExtentRatio);
        EnsureRatio(largestImageCoverageRatio);
        EnsureRatio(totalImageCoverageRatio);

        VisibleWordCount = visibleWordCount;
        VisibleCharacterCount = visibleCharacterCount;
        InvisibleWordCount = invisibleWordCount;
        InvisibleCharacterCount = invisibleCharacterCount;
        TextCoverageRatio = textCoverageRatio;
        TextExtentRatio = textExtentRatio;
        ImageCount = imageCount;
        LargestImageCoverageRatio = largestImageCoverageRatio;
        TotalImageCoverageRatio = totalImageCoverageRatio;
        ImagesInspected = imagesInspected;
        VectorPathCount = vectorPathCount;
    }

    /// <summary>Words drawn with a visible text rendering mode.</summary>
    public int VisibleWordCount { get; }

    /// <summary>Letters and digits in visible words (punctuation and symbols excluded).</summary>
    public int VisibleCharacterCount { get; }

    /// <summary>Words drawn invisibly (PDF text render mode 3 or 7), typical of OCR text layers.</summary>
    public int InvisibleWordCount { get; }

    /// <summary>Letters and digits in invisible words.</summary>
    public int InvisibleCharacterCount { get; }

    /// <summary>Sum of all word box areas, capped at 1.</summary>
    public double TextCoverageRatio { get; }

    /// <summary>Area of the rectangle enclosing all words: how widely text is distributed over the page.</summary>
    public double TextExtentRatio { get; }

    /// <summary>Images at least partly inside the visible page.</summary>
    public int ImageCount { get; }

    /// <summary>Visible area of the largest image.</summary>
    public double LargestImageCoverageRatio { get; }

    /// <summary>Sum of visible image areas, capped at 1 (overlapping images are counted once per image).</summary>
    public double TotalImageCoverageRatio { get; }

    /// <summary>False when images could not be inspected, so image-related evidence is unavailable.</summary>
    public bool ImagesInspected { get; }

    /// <summary>Number of vector paths, or <see langword="null"/> when not available.</summary>
    public int? VectorPathCount { get; }

    private static void EnsureRatio(double value)
    {
        if (!double.IsFinite(value) || value < 0 || value > 1)
        {
            throw new DomainException("Evidence ratios must be finite numbers between 0 and 1.");
        }
    }
}
