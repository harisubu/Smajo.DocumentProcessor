using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Geometry;

/// <summary>Direction in which the source Y coordinate increases.</summary>
public enum VerticalAxisDirection
{
    /// <summary>Y grows upwards (PDF user space and PdfPig visible-page space).</summary>
    Up = 1,

    /// <summary>Y grows downwards (raster images, e.g. future OCR output).</summary>
    Down = 2,
}

/// <summary>
/// Describes a source coordinate system so that rectangles can be normalised into the common
/// top-left, 0..1 page space.
/// </summary>
/// <remarks>
/// The reference rectangle spans [OriginX, OriginX + Width] × [OriginY, OriginY + Height] in source units.
/// For <see cref="VerticalAxisDirection.Up"/>, (OriginX, OriginY) is its lower-left corner; for
/// <see cref="VerticalAxisDirection.Down"/>, its upper-left corner. <see cref="Rotation"/> is the clockwise
/// rotation that still has to be applied to reach the page as displayed: use <see cref="PageRotation.None"/>
/// when the source coordinates are already in displayed orientation.
/// </remarks>
public sealed record CoordinateFrame
{
    public CoordinateFrame(double originX, double originY, double width, double height, VerticalAxisDirection yAxis, PageRotation rotation)
    {
        if (!double.IsFinite(originX) || !double.IsFinite(originY))
        {
            throw new DomainException("Coordinate frame origin must be finite.");
        }

        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(height) || height <= 0)
        {
            throw new DomainException("Coordinate frame width and height must be positive finite numbers.");
        }

        if (!Enum.IsDefined(yAxis))
        {
            throw new DomainException("Unknown vertical axis direction.");
        }

        OriginX = originX;
        OriginY = originY;
        Width = width;
        Height = height;
        YAxis = yAxis;
        Rotation = rotation;
    }

    public double OriginX { get; }

    public double OriginY { get; }

    public double Width { get; }

    public double Height { get; }

    public VerticalAxisDirection YAxis { get; }

    public PageRotation Rotation { get; }

    /// <summary>
    /// PdfPig visible-page space: CropBox-relative, rotation already applied, bottom-left origin, Y up, points.
    /// </summary>
    public static CoordinateFrame VisiblePdfPage(double width, double height) =>
        new(0, 0, width, height, VerticalAxisDirection.Up, PageRotation.None);

    /// <summary>Unrotated PDF user space relative to <paramref name="referenceBox"/>, with /Rotate still to apply.</summary>
    public static CoordinateFrame PdfUserSpace(PageBox referenceBox, PageRotation rotation)
    {
        ArgumentNullException.ThrowIfNull(referenceBox);
        return new CoordinateFrame(referenceBox.X0, referenceBox.Y0, referenceBox.Width, referenceBox.Height, VerticalAxisDirection.Up, rotation);
    }

    /// <summary>A raster image of the displayed page: top-left origin, Y down, pixels.</summary>
    public static CoordinateFrame RasterImage(double widthInPixels, double heightInPixels) =>
        new(0, 0, widthInPixels, heightInPixels, VerticalAxisDirection.Down, PageRotation.None);
}
