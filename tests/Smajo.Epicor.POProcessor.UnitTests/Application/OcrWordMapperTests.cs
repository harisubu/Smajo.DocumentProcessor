using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>Pixel → visible-page points and normalised space, independent of DPI and without re-applying /Rotate.</summary>
public sealed class OcrWordMapperTests
{
    private const int Precision = 9;

    private readonly OcrWordMapper _mapper = new(new PageCoordinateNormalizer());

    [Theory]
    [InlineData(1)] // 72 DPI: one pixel per point
    [InlineData(2)] // 144 DPI
    [InlineData(300d / 72)] // 300 DPI
    public void PixelBox_MapsToPointsAndNormalisedSpace_AtAnyDpi(double pixelsPerPoint)
    {
        // A box at (100, 50) points from the top-left, 200 x 20 points, on an A4 page.
        var geometry = PageGeometry.Unrotated(595, 842);
        var (width, height) = ((int)Math.Round(595 * pixelsPerPoint), (int)Math.Round(842 * pixelsPerPoint));
        var scaleX = width / 595d;
        var scaleY = height / 842d;
        var bounds = new PixelBoundingBox((int)Math.Round(100 * scaleX), (int)Math.Round(50 * scaleY), (int)Math.Round(200 * scaleX), (int)Math.Round(20 * scaleY));

        var word = Assert.Single(_mapper.Map([Word("ACME", bounds)], width, height, geometry));

        Assert.Equal(ExtractionMethod.Ocr, word.ExtractionMethod);
        Assert.Equal(bounds, word.PixelBounds);
        Assert.Equal(bounds.Left / scaleX, word.X, Precision);
        Assert.Equal(842 - (bounds.Bottom / scaleY), word.Y, Precision); // bottom-left origin, Y up
        Assert.Equal(bounds.Width / scaleX, word.Width, Precision);
        Assert.Equal(bounds.Height / scaleY, word.Height, Precision);

        var normalized = word.Normalized!;
        Assert.Equal((double)bounds.Left / width, normalized.X, Precision);
        Assert.Equal((double)bounds.Top / height, normalized.Y, Precision);
        Assert.Equal((double)bounds.Width / width, normalized.Width, Precision);
        Assert.Equal((double)bounds.Height / height, normalized.Height, Precision);
        Assert.Equal(100d / 595, normalized.X, 2);
        Assert.Equal(50d / 842, normalized.Y, 2);
    }

    [Fact]
    public void RotatedPage_IsNotRotatedAgain()
    {
        // A 90-degree page is rendered upright: the raster already shows the displayed (842 x 595) page.
        var geometry = new PageGeometry(new PageBox(0, 0, 595, 842), new PageBox(0, 0, 595, 842), PageRotation.FromDegrees(90), 842, 595);

        var word = Assert.Single(_mapper.Map([Word("Total", new PixelBoundingBox(10, 20, 30, 5))], 842, 595, geometry));

        Assert.Equal(10d / 842, word.Normalized!.X, Precision);
        Assert.Equal(20d / 595, word.Normalized.Y, Precision);
    }

    [Fact]
    public void Confidence_IsKept_AndEmptyOrOutsideWordsAreDropped()
    {
        var geometry = PageGeometry.Unrotated(100, 100);
        IReadOnlyList<OcrRecognizedWord> words =
        [
            Word("Keep", new PixelBoundingBox(0, 0, 10, 10), 0.42),
            Word("  ", new PixelBoundingBox(0, 0, 10, 10)),
            Word("Outside", new PixelBoundingBox(150, 150, 10, 10)),
            Word("Edge", new PixelBoundingBox(95, 95, 10, 10)),
        ];

        var mapped = _mapper.Map(words, 100, 100, geometry);

        Assert.Equal(["Keep", "Edge"], mapped.Select(word => word.Text));
        Assert.Equal(0.42, mapped[0].Confidence);
        Assert.Equal(new PixelBoundingBox(95, 95, 5, 5), mapped[1].PixelBounds); // clipped to the image
    }

    private static OcrRecognizedWord Word(string text, PixelBoundingBox bounds, double? confidence = 0.9) =>
        new(text, bounds, confidence, 0, 0);
}
