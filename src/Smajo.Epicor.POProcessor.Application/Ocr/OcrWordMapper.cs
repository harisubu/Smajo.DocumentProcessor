using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Application.Ocr;

/// <summary>
/// Converts OCR words from raster pixel space into the Phase 2 coordinate conventions.
/// </summary>
/// <remarks>
/// <para>
/// The renderer produces an upright image of the visible page (CropBox clipped to MediaBox, /Rotate applied), so the
/// image frame is <see cref="CoordinateFrame.RasterImage"/>: top-left origin, Y down, <b>no further rotation</b>
/// (applying /Rotate again would rotate twice).
/// </para>
/// <para>For a pixel box (l, t, w, h) in an image of pw × ph pixels on a visible page of W × H points:</para>
/// <list type="bullet">
/// <item>Normalised: x = l / pw, y = t / ph, width = w / pw, height = h / ph (via <see cref="ICoordinateNormalizer"/>).</item>
/// <item>Visible-page points (bottom-left origin, like PdfPig): X = l·W/pw, Y = H − (t + h)·H/ph, Width = w·W/pw, Height = h·H/ph.</item>
/// </list>
/// <para>Both depend only on ratios, so results are independent of the DPI used.</para>
/// </remarks>
public sealed class OcrWordMapper
{
    private readonly ICoordinateNormalizer _normalizer;

    public OcrWordMapper(ICoordinateNormalizer normalizer)
    {
        _normalizer = normalizer;
    }

    /// <summary>Maps <paramref name="words"/> recognised in an image of the given size onto <paramref name="geometry"/>.</summary>
    public IReadOnlyList<ExtractedWord> Map(
        IReadOnlyList<OcrRecognizedWord> words,
        int imagePixelWidth,
        int imagePixelHeight,
        PageGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentOutOfRangeException.ThrowIfLessThan(imagePixelWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(imagePixelHeight, 1);

        var frame = CoordinateFrame.RasterImage(imagePixelWidth, imagePixelHeight);
        var scaleX = geometry.Width / imagePixelWidth;
        var scaleY = geometry.Height / imagePixelHeight;
        var result = new List<ExtractedWord>(words.Count);

        foreach (var word in words)
        {
            if (string.IsNullOrWhiteSpace(word.Text) || Clip(word.Bounds, imagePixelWidth, imagePixelHeight) is not { } box)
            {
                continue;
            }

            result.Add(new ExtractedWord(
                word.Text.Trim(),
                box.Left * scaleX,
                geometry.Height - (box.Bottom * scaleY),
                box.Width * scaleX,
                box.Height * scaleY,
                word.Confidence is { } confidence ? Math.Clamp(confidence, 0, 1) : null,
                _normalizer.Normalize(new SourceRectangle(box.Left, box.Top, box.Width, box.Height), frame),
                isVisible: true,
                ExtractionMethod.Ocr,
                box));
        }

        return result;
    }

    private static PixelBoundingBox? Clip(PixelBoundingBox box, int width, int height)
    {
        var left = Math.Min(box.Left, width);
        var top = Math.Min(box.Top, height);
        var right = Math.Min(box.Right, width);
        var bottom = Math.Min(box.Bottom, height);
        return right > left && bottom > top ? new PixelBoundingBox(left, top, right - left, bottom - top) : null;
    }
}
