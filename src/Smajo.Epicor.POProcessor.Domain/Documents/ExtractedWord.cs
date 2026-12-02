using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Domain.Documents;

/// <summary>
/// A single word extracted from a page, together with its bounding box.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="X"/>, <see cref="Y"/>, <see cref="Width"/> and <see cref="Height"/> are the original coordinates in
/// <b>visible-page space</b>, as reported by PdfPig: the origin is the bottom-left corner of the page as
/// displayed (CropBox clipped to MediaBox, /Rotate applied), the Y axis points upwards and the unit is the
/// PDF point (1/72 inch). The box is the axis-aligned envelope of the word's (possibly rotated) rectangle.
/// </para>
/// <para><see cref="Normalized"/> holds the same box in the common top-left, 0..1 page space.</para>
/// <para>
/// OCR words use exactly the same conventions: their pixel boxes are converted into visible-page points and into
/// the same normalised space, so PDF-text and OCR words can be compared directly.
/// </para>
/// </remarks>
public sealed record ExtractedWord
{
    /// <summary>Lowest confidence value accepted.</summary>
    public const double MinimumConfidence = 0d;

    /// <summary>Highest confidence value accepted.</summary>
    public const double MaximumConfidence = 1d;

    public ExtractedWord(
        string text,
        double x,
        double y,
        double width,
        double height,
        double? confidence = null,
        NormalizedBoundingBox? normalized = null,
        bool isVisible = true,
        ExtractionMethod extractionMethod = ExtractionMethod.PdfText,
        PixelBoundingBox? pixelBounds = null)
    {
        if (!Enum.IsDefined(extractionMethod))
        {
            throw new DomainException("Unknown extraction method.");
        }

        if (pixelBounds is not null && extractionMethod != ExtractionMethod.Ocr)
        {
            throw new DomainException("Pixel bounds are only recorded for OCR words.");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new DomainException("An extracted word must contain text.");
        }

        EnsureFinite(x, nameof(x));
        EnsureFinite(y, nameof(y));
        EnsureFiniteNonNegative(width, nameof(width));
        EnsureFiniteNonNegative(height, nameof(height));

        if (confidence is { } value && (double.IsNaN(value) || value < MinimumConfidence || value > MaximumConfidence))
        {
            throw new DomainException($"Confidence must be between {MinimumConfidence} and {MaximumConfidence}.");
        }

        Text = text;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        Confidence = confidence;
        Normalized = normalized;
        IsVisible = isVisible;
        ExtractionMethod = extractionMethod;
        PixelBounds = pixelBounds;
    }

    /// <summary>Where the word came from: the PDF text layer or OCR of the rendered page.</summary>
    public ExtractionMethod ExtractionMethod { get; }

    /// <summary>
    /// For OCR words: the box reported by the OCR engine in the rendered image (top-left origin, pixels); see
    /// <see cref="PageOcrResult.Raster"/> for the image size. Null for PDF-text words.
    /// </summary>
    public PixelBoundingBox? PixelBounds { get; }

    /// <summary>
    /// The box in normalised top-left 0..1 page space, or <see langword="null"/> when the word lies entirely outside
    /// the visible page (or normalisation was not performed).
    /// </summary>
    public NormalizedBoundingBox? Normalized { get; }

    /// <summary>
    /// False when the word is drawn with an invisible text rendering mode (PDF Tr 3/7), which is typical of OCR
    /// text layers placed over scanned images.
    /// </summary>
    public bool IsVisible { get; }

    /// <summary>The word text.</summary>
    public string Text { get; }

    /// <summary>Left edge of the bounding box, in PDF points from the page's left edge.</summary>
    public double X { get; }

    /// <summary>Bottom edge of the bounding box, in PDF points from the page's bottom edge.</summary>
    public double Y { get; }

    /// <summary>Bounding box width in PDF points.</summary>
    public double Width { get; }

    /// <summary>Bounding box height in PDF points.</summary>
    public double Height { get; }

    /// <summary>
    /// OCR engine confidence in the range 0..1 (Tesseract's 0–100 word confidence divided by 100). It describes the
    /// engine's certainty about the characters only, not the business correctness of any value. Always
    /// <see langword="null"/> for <see cref="ExtractionMethod.PdfText"/>, because the PDF text layer carries no confidence.
    /// </summary>
    public double? Confidence { get; }

    /// <summary>Top edge of the bounding box (<see cref="Y"/> + <see cref="Height"/>).</summary>
    public double Top => Y + Height;

    /// <summary>Right edge of the bounding box (<see cref="X"/> + <see cref="Width"/>).</summary>
    public double Right => X + Width;

    private static void EnsureFinite(double value, string name)
    {
        if (!double.IsFinite(value))
        {
            throw new DomainException($"Word coordinate '{name}' must be a finite number.");
        }
    }

    private static void EnsureFiniteNonNegative(double value, string name)
    {
        EnsureFinite(value, name);
        if (value < 0)
        {
            throw new DomainException($"Word dimension '{name}' must not be negative.");
        }
    }
}
