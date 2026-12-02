using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>
/// Mathematical tests of the normalisation transform. Expected values are derived by hand from the definition
/// (top-left origin, Y down, fractions of the displayed page; clockwise /Rotate).
/// </summary>
public sealed class PageCoordinateNormalizerTests
{
    private const int Precision = 9;

    private readonly PageCoordinateNormalizer _normalizer = new();

    /// <summary>A deliberately non-square frame with a non-zero origin: 200 × 100 starting at (100, 50).</summary>
    private static CoordinateFrame OffsetFrame(int rotation) =>
        new(100, 50, 200, 100, VerticalAxisDirection.Up, PageRotation.FromDegrees(rotation));

    [Fact]
    public void Portrait_BottomLeftCornerBox_MapsToBottomLeftOfNormalizedSpace()
    {
        var frame = CoordinateFrame.VisiblePdfPage(595, 842);

        var box = Normalize(new SourceRectangle(0, 0, 59.5, 84.2), frame);

        AssertBox(box, x: 0, y: 0.9, width: 0.1, height: 0.1);
    }

    [Theory]
    [InlineData(0, 757.8, 0.0, 0.0)] // top-left
    [InlineData(535.5, 757.8, 0.9, 0.0)] // top-right
    [InlineData(0, 0, 0.0, 0.9)] // bottom-left
    [InlineData(535.5, 0, 0.9, 0.9)] // bottom-right
    [InlineData(267.75, 378.9, 0.45, 0.45)] // centre
    public void Portrait_CornerAndCentreBoxes_MapExactly(double x, double y, double expectedX, double expectedY)
    {
        var frame = CoordinateFrame.VisiblePdfPage(595, 842);

        var box = Normalize(new SourceRectangle(x, y, 59.5, 84.2), frame);

        AssertBox(box, expectedX, expectedY, 0.1, 0.1);
    }

    [Fact]
    public void Landscape_BoxIsScaledByLandscapeDimensions()
    {
        var frame = CoordinateFrame.VisiblePdfPage(842, 595);

        var box = Normalize(new SourceRectangle(421, 297.5, 84.2, 59.5), frame);

        AssertBox(box, x: 0.5, y: 0.4, width: 0.1, height: 0.1);
    }

    [Fact]
    public void NonZeroOrigin_IsSubtractedBeforeScaling()
    {
        // Frame spans x 100..300, y 50..150. Rectangle (100,130)-(120,150) is the top-left 10 % × 20 %.
        var box = Normalize(new SourceRectangle(100, 130, 20, 20), OffsetFrame(0));

        AssertBox(box, x: 0, y: 0, width: 0.1, height: 0.2);
    }

    /// <summary>
    /// The unrotated top-left box (a 0..0.1, b 0..0.2) follows the page corner it belongs to under clockwise rotation.
    /// </summary>
    [Theory]
    [InlineData(0, 0.0, 0.0, 0.1, 0.2)]
    [InlineData(90, 0.8, 0.0, 0.2, 0.1)] // top-left corner turns to the top-right
    [InlineData(180, 0.9, 0.8, 0.1, 0.2)] // … to the bottom-right
    [InlineData(270, 0.0, 0.9, 0.2, 0.1)] // … to the bottom-left
    public void Rotation_TopLeftBox_MovesClockwise(int rotation, double x, double y, double width, double height)
    {
        var box = Normalize(new SourceRectangle(100, 130, 20, 20), OffsetFrame(rotation));

        AssertBox(box, x, y, width, height);
    }

    [Theory]
    [InlineData(0, 0.9, 0.8, 0.1, 0.2)]
    [InlineData(90, 0.0, 0.9, 0.2, 0.1)]
    [InlineData(180, 0.0, 0.0, 0.1, 0.2)]
    [InlineData(270, 0.8, 0.0, 0.2, 0.1)]
    public void Rotation_BottomRightBox_MovesClockwise(int rotation, double x, double y, double width, double height)
    {
        var box = Normalize(new SourceRectangle(280, 50, 20, 20), OffsetFrame(rotation));

        AssertBox(box, x, y, width, height);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Rotation_CentredBox_StaysCentred(int rotation)
    {
        var box = Normalize(new SourceRectangle(180, 90, 40, 20), OffsetFrame(rotation));

        AssertBox(box, 0.4, 0.4, 0.2, 0.2);
    }

    [Fact]
    public void YDownFrame_ForRasterImages_DoesNotFlip()
    {
        var box = Normalize(new SourceRectangle(100, 50, 200, 100), CoordinateFrame.RasterImage(1000, 500));

        AssertBox(box, x: 0.1, y: 0.1, width: 0.2, height: 0.2);
    }

    [Fact]
    public void PartlyOutsidePage_IsClippedAndFlagged()
    {
        var frame = CoordinateFrame.VisiblePdfPage(100, 100);

        var box = Normalize(new SourceRectangle(-10, -10, 30, 30), frame);

        AssertBox(box, x: 0, y: 0.8, width: 0.2, height: 0.2);
        Assert.True(box.IsClipped);
    }

    [Fact]
    public void InsidePage_IsNotFlaggedAsClipped()
    {
        var box = Normalize(new SourceRectangle(10, 10, 10, 10), CoordinateFrame.VisiblePdfPage(100, 100));

        Assert.False(box.IsClipped);
    }

    [Theory]
    [InlineData(200, 200)]
    [InlineData(-50, 10)]
    [InlineData(10, -50)]
    public void EntirelyOutsidePage_ReturnsNull(double x, double y)
    {
        var box = _normalizer.Normalize(new SourceRectangle(x, y, 10, 10), CoordinateFrame.VisiblePdfPage(100, 100));

        Assert.Null(box);
    }

    [Theory]
    [InlineData(double.NaN, 0, 1, 1)]
    [InlineData(0, double.PositiveInfinity, 1, 1)]
    [InlineData(0, 0, -1, 1)]
    [InlineData(0, 0, 1, -1)]
    public void InvalidRectangle_Throws(double x, double y, double width, double height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => _normalizer.Normalize(new SourceRectangle(x, y, width, height), CoordinateFrame.VisiblePdfPage(100, 100)));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(-1, 100)]
    [InlineData(double.NaN, 100)]
    [InlineData(100, double.PositiveInfinity)]
    public void InvalidPageDimensions_AreRejected(double width, double height)
    {
        Assert.Throws<DomainException>(() => CoordinateFrame.VisiblePdfPage(width, height));
    }

    [Fact]
    public void HugeCoordinates_ThatOverflow_AreRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => _normalizer.Normalize(new SourceRectangle(-double.MaxValue, 0, double.MaxValue, 1), CoordinateFrame.VisiblePdfPage(1e-300, 1)));
    }

    [Theory]
    [InlineData(0, VerticalAxisDirection.Up)]
    [InlineData(90, VerticalAxisDirection.Up)]
    [InlineData(180, VerticalAxisDirection.Up)]
    [InlineData(270, VerticalAxisDirection.Up)]
    [InlineData(0, VerticalAxisDirection.Down)]
    [InlineData(90, VerticalAxisDirection.Down)]
    [InlineData(180, VerticalAxisDirection.Down)]
    [InlineData(270, VerticalAxisDirection.Down)]
    public void Denormalize_IsTheInverseOfNormalize(int rotation, VerticalAxisDirection yAxis)
    {
        var frame = new CoordinateFrame(-30, 70, 612, 792, yAxis, PageRotation.FromDegrees(rotation));
        var original = new SourceRectangle(12.5, 140.25, 233.75, 61.5);

        var roundTrip = _normalizer.Denormalize(Normalize(original, frame), frame);

        Assert.Equal(original.X, roundTrip.X, Precision);
        Assert.Equal(original.Y, roundTrip.Y, Precision);
        Assert.Equal(original.Width, roundTrip.Width, Precision);
        Assert.Equal(original.Height, roundTrip.Height, Precision);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(90, 90)]
    [InlineData(-90, 270)]
    [InlineData(450, 90)]
    [InlineData(-180, 180)]
    [InlineData(720, 0)]
    public void PageRotation_NormalisesMultiplesOf90(int input, int expected)
    {
        Assert.Equal(expected, PageRotation.FromDegrees(input).Degrees);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(1)]
    public void PageRotation_RejectsNonQuarterTurns(int degrees)
    {
        Assert.Throws<DomainException>(() => PageRotation.FromDegrees(degrees));
    }

    private NormalizedBoundingBox Normalize(SourceRectangle rectangle, CoordinateFrame frame)
    {
        var box = _normalizer.Normalize(rectangle, frame);
        Assert.NotNull(box);
        return box;
    }

    private static void AssertBox(NormalizedBoundingBox box, double x, double y, double width, double height)
    {
        Assert.Equal(x, box.X, Precision);
        Assert.Equal(y, box.Y, Precision);
        Assert.Equal(width, box.Width, Precision);
        Assert.Equal(height, box.Height, Precision);
    }
}
