using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Geometry;

/// <summary>
/// A bounding box in the common normalised page space: origin at the top-left corner of the page as displayed,
/// X to the right, Y downwards, both expressed as a fraction (0.0–1.0) of the displayed page width and height.
/// </summary>
public sealed record NormalizedBoundingBox
{
    /// <summary>Tolerance for floating-point rounding at the page edges.</summary>
    public const double EdgeTolerance = 1e-9;

    public NormalizedBoundingBox(double x, double y, double width, double height, bool isClipped)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height))
        {
            throw new DomainException("Normalised coordinates must be finite numbers.");
        }

        if (x < -EdgeTolerance || y < -EdgeTolerance || width < 0 || height < 0
            || x + width > 1 + EdgeTolerance || y + height > 1 + EdgeTolerance)
        {
            throw new DomainException("Normalised bounding boxes must lie within 0.0–1.0.");
        }

        X = x;
        Y = y;
        Width = width;
        Height = height;
        IsClipped = isClipped;
    }

    /// <summary>Left edge (0 = left edge of the displayed page).</summary>
    public double X { get; }

    /// <summary>Top edge (0 = top edge of the displayed page).</summary>
    public double Y { get; }

    public double Width { get; }

    public double Height { get; }

    /// <summary>True when the source rectangle extended beyond the reference box and was clipped to it.</summary>
    public bool IsClipped { get; }

    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double Area => Width * Height;
}
