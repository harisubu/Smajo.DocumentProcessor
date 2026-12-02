using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Application.Coordinates;

/// <summary>
/// Normalises rectangles into the common top-left 0..1 page space.
/// </summary>
/// <remarks>
/// <para>For a frame with origin (Ox, Oy), size (W, H), Y direction and clockwise rotation r:</para>
/// <list type="number">
/// <item>Scale into the unrotated unit square: u = (x − Ox) / W, v = (y − Oy) / H.</item>
/// <item>Move to a top-left origin: a = u; b = 1 − v for Y-up frames, b = v for Y-down frames.</item>
/// <item>
/// Apply the clockwise display rotation to each corner (a, b):
/// 0° → (a, b); 90° → (1 − b, a); 180° → (1 − a, 1 − b); 270° → (b, 1 − a).
/// </item>
/// <item>Take the axis-aligned envelope of the transformed corners and clip it to [0, 1].</item>
/// </list>
/// <see cref="Denormalize"/> applies the inverse steps in reverse order.
/// </remarks>
public sealed class PageCoordinateNormalizer : ICoordinateNormalizer
{
    private const double Tolerance = NormalizedBoundingBox.EdgeTolerance;

    /// <inheritdoc />
    public NormalizedBoundingBox? Normalize(SourceRectangle rectangle, CoordinateFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Validate(rectangle);

        var u0 = (rectangle.X - frame.OriginX) / frame.Width;
        var u1 = (rectangle.X + rectangle.Width - frame.OriginX) / frame.Width;
        var v0 = (rectangle.Y - frame.OriginY) / frame.Height;
        var v1 = (rectangle.Y + rectangle.Height - frame.OriginY) / frame.Height;

        var (b0, b1) = frame.YAxis == VerticalAxisDirection.Up ? (1 - v1, 1 - v0) : (v0, v1);
        var (ax, ay) = Rotate(u0, b0, frame.Rotation);
        var (bx, by) = Rotate(u1, b1, frame.Rotation);

        var left = Math.Min(ax, bx);
        var right = Math.Max(ax, bx);
        var top = Math.Min(ay, by);
        var bottom = Math.Max(ay, by);

        if (!double.IsFinite(left) || !double.IsFinite(right) || !double.IsFinite(top) || !double.IsFinite(bottom))
        {
            throw new ArgumentOutOfRangeException(nameof(rectangle), "The rectangle cannot be represented in normalised coordinates.");
        }

        if (right < 0 || left > 1 || bottom < 0 || top > 1)
        {
            return null;
        }

        var isClipped = left < -Tolerance || top < -Tolerance || right > 1 + Tolerance || bottom > 1 + Tolerance;
        left = Math.Clamp(left, 0, 1);
        right = Math.Clamp(right, 0, 1);
        top = Math.Clamp(top, 0, 1);
        bottom = Math.Clamp(bottom, 0, 1);

        return new NormalizedBoundingBox(left, top, right - left, bottom - top, isClipped);
    }

    /// <inheritdoc />
    public SourceRectangle Denormalize(NormalizedBoundingBox box, CoordinateFrame frame)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(frame);

        var (a0, b0) = InverseRotate(box.X, box.Y, frame.Rotation);
        var (a1, b1) = InverseRotate(box.Right, box.Bottom, frame.Rotation);

        var uMin = Math.Min(a0, a1);
        var uMax = Math.Max(a0, a1);
        var bMin = Math.Min(b0, b1);
        var bMax = Math.Max(b0, b1);
        var (vMin, vMax) = frame.YAxis == VerticalAxisDirection.Up ? (1 - bMax, 1 - bMin) : (bMin, bMax);

        return new SourceRectangle(
            frame.OriginX + (uMin * frame.Width),
            frame.OriginY + (vMin * frame.Height),
            (uMax - uMin) * frame.Width,
            (vMax - vMin) * frame.Height);
    }

    /// <summary>Clockwise rotation of a point in the top-left unit square.</summary>
    private static (double X, double Y) Rotate(double a, double b, PageRotation rotation) => rotation.Degrees switch
    {
        0 => (a, b),
        90 => (1 - b, a),
        180 => (1 - a, 1 - b),
        270 => (b, 1 - a),
        _ => throw new ArgumentOutOfRangeException(nameof(rotation)),
    };

    private static (double A, double B) InverseRotate(double x, double y, PageRotation rotation) => rotation.Degrees switch
    {
        0 => (x, y),
        90 => (y, 1 - x),
        180 => (1 - x, 1 - y),
        270 => (1 - y, x),
        _ => throw new ArgumentOutOfRangeException(nameof(rotation)),
    };

    private static void Validate(SourceRectangle rectangle)
    {
        if (!double.IsFinite(rectangle.X) || !double.IsFinite(rectangle.Y)
            || !double.IsFinite(rectangle.Width) || !double.IsFinite(rectangle.Height))
        {
            throw new ArgumentOutOfRangeException(nameof(rectangle), "Rectangle coordinates must be finite numbers.");
        }

        if (rectangle.Width < 0 || rectangle.Height < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rectangle), "Rectangle width and height must not be negative.");
        }
    }
}
