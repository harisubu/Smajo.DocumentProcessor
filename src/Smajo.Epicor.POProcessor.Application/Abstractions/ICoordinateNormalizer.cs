using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// An axis-aligned rectangle in source units, spanning [X, X + Width] × [Y, Y + Height] of its
/// <see cref="CoordinateFrame"/>. With a Y-up frame (X, Y) is the lower-left corner; with a Y-down frame, the upper-left.
/// </summary>
public readonly record struct SourceRectangle(double X, double Y, double Width, double Height);

/// <summary>
/// Converts rectangles between a source coordinate frame and the common normalised page space
/// (top-left origin, X right, Y down, 0.0–1.0 of the displayed page). Shared by PDF-text extraction and future OCR.
/// </summary>
public interface ICoordinateNormalizer
{
    /// <summary>
    /// Normalises <paramref name="rectangle"/>. Parts outside the frame's reference box are clipped
    /// (<see cref="NormalizedBoundingBox.IsClipped"/>).
    /// </summary>
    /// <returns>The normalised box, or <see langword="null"/> when the rectangle lies entirely outside the reference box.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The rectangle has non-finite values or a negative size.</exception>
    NormalizedBoundingBox? Normalize(SourceRectangle rectangle, CoordinateFrame frame);

    /// <summary>Inverse of <see cref="Normalize"/> for boxes that were not clipped.</summary>
    SourceRectangle Denormalize(NormalizedBoundingBox box, CoordinateFrame frame);
}
