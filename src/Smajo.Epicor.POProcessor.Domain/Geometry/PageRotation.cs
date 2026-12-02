using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Geometry;

/// <summary>
/// A page rotation in degrees clockwise, as defined by the PDF /Rotate entry: 0, 90, 180 or 270.
/// </summary>
public readonly record struct PageRotation
{
    private const int FullTurnDegrees = 360;
    private const int QuarterTurnDegrees = 90;

    private PageRotation(int degrees)
    {
        Degrees = degrees;
    }

    /// <summary>No rotation.</summary>
    public static PageRotation None { get; } = new(0);

    /// <summary>Clockwise rotation in degrees: 0, 90, 180 or 270.</summary>
    public int Degrees { get; }

    /// <summary>Whether the rotation swaps the page's horizontal and vertical axes (90 or 270 degrees).</summary>
    public bool SwapsAxes => Degrees is 90 or 270;

    /// <summary>
    /// Creates a rotation from any multiple of 90 degrees, normalising it into 0..270 (for example -90 → 270, 450 → 90).
    /// </summary>
    /// <exception cref="DomainException">The value is not a multiple of 90.</exception>
    public static PageRotation FromDegrees(int degrees)
    {
        if (degrees % QuarterTurnDegrees != 0)
        {
            throw new DomainException("Page rotation must be a multiple of 90 degrees.");
        }

        return new PageRotation(((degrees % FullTurnDegrees) + FullTurnDegrees) % FullTurnDegrees);
    }

    public override string ToString() => $"{Degrees}°";
}
