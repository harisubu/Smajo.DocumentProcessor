using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Geometry;

/// <summary>
/// A PDF page boundary box (MediaBox or CropBox) in unrotated PDF user space, in points.
/// (X0, Y0) is the lower-left corner and (X1, Y1) the upper-right corner. The origin need not be (0, 0).
/// </summary>
public sealed record PageBox
{
    public PageBox(double x0, double y0, double x1, double y1)
    {
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
        {
            throw new DomainException("Page box coordinates must be finite numbers.");
        }

        if (x1 <= x0 || y1 <= y0)
        {
            throw new DomainException("A page box must have a positive width and height.");
        }

        X0 = x0;
        Y0 = y0;
        X1 = x1;
        Y1 = y1;
    }

    public double X0 { get; }

    public double Y0 { get; }

    public double X1 { get; }

    public double Y1 { get; }

    public double Width => X1 - X0;

    public double Height => Y1 - Y0;
}
