using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Rendering;

/// <summary>Pixel size and effective resolution of a page rendering.</summary>
/// <param name="PixelWidth">Bitmap width.</param>
/// <param name="PixelHeight">Bitmap height.</param>
/// <param name="Dpi">Effective DPI (the configured DPI, or lower when the page had to be scaled down to fit the limits).</param>
public readonly record struct RenderSize(int PixelWidth, int PixelHeight, double Dpi)
{
    public long PixelCount => (long)PixelWidth * PixelHeight;
}

/// <summary>
/// Computes the bitmap size for a page from its visible size in points and the rendering limits. Used by the
/// renderer and by the OCR pipeline (for the document pixel budget), so both always agree.
/// </summary>
public static class RenderSizeCalculator
{
    private const double PointsPerInch = 72d;

    /// <summary>Guards against floating-point noise pushing an exact size to the next lower pixel.</summary>
    private const double RoundingEpsilon = 1e-6;

    /// <exception cref="OcrProcessingException">
    /// <see cref="OcrErrorCode.PageTooLarge"/> when the page cannot fit the limits at <see cref="PageRenderingOptions.MinimumDpi"/>;
    /// <see cref="OcrErrorCode.RenderingFailed"/> for a non-positive page size.
    /// </exception>
    public static RenderSize Calculate(double widthInPoints, double heightInPoints, PageRenderingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!double.IsFinite(widthInPoints) || !double.IsFinite(heightInPoints) || widthInPoints <= 0 || heightInPoints <= 0)
        {
            throw new OcrProcessingException(OcrErrorCode.RenderingFailed, "The page has no renderable area.");
        }

        var scale = options.Dpi / PointsPerInch;
        var width = widthInPoints * scale;
        var height = heightInPoints * scale;

        var factor = Math.Min(
            1d,
            Math.Min(
                Math.Min(options.MaxPageWidthPixels / width, options.MaxPageHeightPixels / height),
                Math.Sqrt(options.MaxPixelsPerPage / (width * height))));

        // MinimumDpi limits how far an oversized page may be scaled down; it does not reject a configured low DPI.
        var dpi = options.Dpi * factor;
        if (factor < 1 && dpi < options.MinimumDpi - RoundingEpsilon)
        {
            throw new OcrProcessingException(
                OcrErrorCode.PageTooLarge,
                $"The page is too large to render within the configured pixel limits at {options.MinimumDpi} DPI or more.");
        }

        var pixelWidth = Math.Max(1, (int)Math.Floor((width * factor) + RoundingEpsilon));
        var pixelHeight = Math.Max(1, (int)Math.Floor((height * factor) + RoundingEpsilon));
        return new RenderSize(pixelWidth, pixelHeight, dpi);
    }
}
