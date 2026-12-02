using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Geometry;

/// <summary>
/// A box in raster pixel space: origin at the top-left pixel of the rendered page image, X to the right, Y downwards.
/// Spans the pixels [Left, Left + Width) × [Top, Top + Height).
/// </summary>
public sealed record PixelBoundingBox
{
    public PixelBoundingBox(int left, int top, int width, int height)
    {
        if (left < 0 || top < 0 || width < 0 || height < 0)
        {
            throw new DomainException("Pixel bounding boxes must not have negative coordinates or sizes.");
        }

        Left = left;
        Top = top;
        Width = width;
        Height = height;
    }

    public int Left { get; }

    public int Top { get; }

    public int Width { get; }

    public int Height { get; }

    public int Right => Left + Width;

    public int Bottom => Top + Height;
}
