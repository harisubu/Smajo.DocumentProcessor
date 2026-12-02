using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Geometry;

/// <summary>
/// Page boundary boxes, rotation and the size of the page as displayed.
/// </summary>
/// <remarks>
/// <see cref="MediaBox"/> and <see cref="CropBox"/> are in unrotated PDF user space. <see cref="Width"/> and
/// <see cref="Height"/> describe the <b>visible page</b>: the CropBox (clipped to the MediaBox) after the
/// rotation is applied. They are therefore swapped for 90/270-degree pages. Raw word and image coordinates
/// are expressed in this visible-page space.
/// </remarks>
public sealed record PageGeometry
{
    public PageGeometry(PageBox mediaBox, PageBox cropBox, PageRotation rotation, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(mediaBox);
        ArgumentNullException.ThrowIfNull(cropBox);

        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(height) || height <= 0)
        {
            throw new DomainException("Page dimensions must be positive finite numbers.");
        }

        MediaBox = mediaBox;
        CropBox = cropBox;
        Rotation = rotation;
        Width = width;
        Height = height;
    }

    public PageBox MediaBox { get; }

    /// <summary>The reference box for the visible page and for normalisation.</summary>
    public PageBox CropBox { get; }

    public PageRotation Rotation { get; }

    /// <summary>Visible page width in points (after rotation).</summary>
    public double Width { get; }

    /// <summary>Visible page height in points (after rotation).</summary>
    public double Height { get; }

    /// <summary>The frame in which raw word and image coordinates are expressed.</summary>
    public CoordinateFrame VisibleFrame => CoordinateFrame.VisiblePdfPage(Width, Height);

    /// <summary>An unrotated page whose MediaBox and CropBox start at the origin.</summary>
    public static PageGeometry Unrotated(double width, double height)
    {
        var box = new PageBox(0, 0, width, height);
        return new PageGeometry(box, box, PageRotation.None, width, height);
    }
}
