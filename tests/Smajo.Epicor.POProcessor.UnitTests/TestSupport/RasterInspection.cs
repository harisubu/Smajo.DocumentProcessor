using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.UnitTests.TestSupport;

/// <summary>Pixel-level helpers for asserting where content was rendered.</summary>
internal static class RasterInspection
{
    private const byte DarkThreshold = 128;

    /// <summary>The bounding box of all dark pixels in a Gray8 image, or null when the image is blank.</summary>
    public static PixelBoundingBox? DarkBounds(RenderedPageImage image)
    {
        var pixels = image.Pixels;
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (var y = 0; y < image.PixelHeight; y++)
        {
            var row = pixels.Slice(y * image.Stride, image.PixelWidth);
            for (var x = 0; x < image.PixelWidth; x++)
            {
                if (row[x] < DarkThreshold)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            }
        }

        return right < 0 ? null : new PixelBoundingBox(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>A pixel box as a fraction of the image (top-left origin), for comparison with normalised boxes.</summary>
    public static (double X, double Y, double Width, double Height) Fraction(PixelBoundingBox box, RenderedPageImage image) =>
        ((double)box.Left / image.PixelWidth, (double)box.Top / image.PixelHeight,
            (double)box.Width / image.PixelWidth, (double)box.Height / image.PixelHeight);
}
