using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Domain.Documents;

/// <summary>
/// An image placed on a page. Only placement metadata is kept; image data is never decoded or stored.
/// </summary>
/// <remarks>X/Y/Width/Height are in visible-page space (points, bottom-left origin), like word coordinates.</remarks>
public sealed record ExtractedImage
{
    public ExtractedImage(
        double x,
        double y,
        double width,
        double height,
        int? pixelWidth,
        int? pixelHeight,
        bool isInline,
        NormalizedBoundingBox? normalized)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height))
        {
            throw new DomainException("Image coordinates must be finite numbers.");
        }

        if (width < 0 || height < 0 || pixelWidth < 0 || pixelHeight < 0)
        {
            throw new DomainException("Image dimensions must not be negative.");
        }

        X = x;
        Y = y;
        Width = width;
        Height = height;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        IsInline = isInline;
        Normalized = normalized;
    }

    public double X { get; }

    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    /// <summary>Image width in samples (pixels), when declared by the PDF.</summary>
    public int? PixelWidth { get; }

    /// <summary>Image height in samples (pixels), when declared by the PDF.</summary>
    public int? PixelHeight { get; }

    /// <summary>True for inline images (BI … EI), false for image XObjects.</summary>
    public bool IsInline { get; }

    /// <summary>Normalised placement, or <see langword="null"/> when the image lies entirely outside the visible page.</summary>
    public NormalizedBoundingBox? Normalized { get; }
}
