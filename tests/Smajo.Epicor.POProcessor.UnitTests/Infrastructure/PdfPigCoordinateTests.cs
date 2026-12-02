using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

/// <summary>
/// End-to-end coordinate tests: PdfPig extraction plus normalisation on synthetic PDFs with rotations,
/// non-zero page-box origins and landscape pages.
/// </summary>
/// <remarks>
/// Strategy: the same content is extracted once from an unrotated page whose MediaBox starts at (0,0). Its
/// coordinates are then exactly PDF user space. The expected normalised box for a rotated or offset page is the
/// generic transform of that user-space box with frame (CropBox, /Rotate). This checks PdfPig's visible-space
/// conventions and our normalisation together, without hard-coding font metrics.
/// </remarks>
public sealed class PdfPigCoordinateTests : IDisposable
{
    private const int Precision = 6;
    private const string WordText = "Corner";

    private readonly TemporaryDirectory _directory = new();
    private readonly ICoordinateNormalizer _normalizer = new PageCoordinateNormalizer();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task RotatedPage_WordAndImage_MatchTheUserSpaceTransform(int rotation)
    {
        var userSpaceWord = await ReferenceWordAsync(page => page.Text(WordText, 50, 780), 595, 842);
        var userSpaceImage = new SourceRectangle(100, 600, 100, 200);
        var frame = CoordinateFrame.PdfUserSpace(new PageBox(0, 0, 595, 842), PageRotation.FromDegrees(rotation));

        var page = await ExtractSinglePageAsync(builder => builder.AddPage().WithRotation(rotation)
            .Text(WordText, 50, 780)
            .Image(userSpaceImage.X, userSpaceImage.Y, userSpaceImage.Width, userSpaceImage.Height));

        Assert.Equal(rotation, page.Rotation);
        Assert.Equal(rotation is 90 or 270 ? 842 : 595, page.Width, Precision);
        Assert.Equal(rotation is 90 or 270 ? 595 : 842, page.Height, Precision);
        AssertSameBox(Normalize(userSpaceImage, frame), Assert.Single(page.Graphics.Images).Normalized);
        AssertSameBox(Normalize(userSpaceWord, frame), Assert.Single(page.Words).Normalized, WordTolerance(page));
    }

    [Theory]
    [InlineData(0, false, true)] // upright: near the top-left
    [InlineData(90, true, true)] // turned clockwise: the user-space top-left corner is displayed top-right
    [InlineData(180, true, false)] // upside down: bottom-right
    [InlineData(270, false, false)] // turned counter-clockwise: bottom-left
    public async Task RotatedPage_TopLeftContent_AppearsInTheExpectedDisplayedCorner(int rotation, bool right, bool top)
    {
        var page = await ExtractSinglePageAsync(builder => builder.AddPage().WithRotation(rotation).Text(WordText, 20, 815));

        var box = Assert.Single(page.Words).Normalized!;
        var centreX = box.X + (box.Width / 2);
        var centreY = box.Y + (box.Height / 2);

        Assert.True(right ? centreX > 0.9 : centreX < 0.1, $"centre X {centreX}");
        Assert.True(top ? centreY < 0.1 : centreY > 0.9, $"centre Y {centreY}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task NonZeroMediaAndCropBoxOrigin_IsTakenIntoAccount(int rotation)
    {
        // Reference page large enough to hold the user-space position (200, 900) at the same coordinates.
        var userSpaceWord = await ReferenceWordAsync(page => page.Text(WordText, 200, 900), 1000, 1000);
        var cropBox = new PageBox(150, 250, 650, 950);
        var frame = CoordinateFrame.PdfUserSpace(cropBox, PageRotation.FromDegrees(rotation));

        var page = await ExtractSinglePageAsync(builder => builder.AddPage()
            .WithMediaBox(100, 200, 712, 992)
            .WithCropBox(cropBox.X0, cropBox.Y0, cropBox.X1, cropBox.Y1)
            .WithRotation(rotation)
            .Text(WordText, 200, 900)
            .Image(200, 300, 100, 100));

        Assert.Equal(new PageBox(100, 200, 712, 992), page.Geometry.MediaBox);
        Assert.Equal(cropBox, page.Geometry.CropBox);
        AssertSameBox(Normalize(new SourceRectangle(200, 300, 100, 100), frame), Assert.Single(page.Graphics.Images).Normalized);
        AssertSameBox(Normalize(userSpaceWord, frame), Assert.Single(page.Words).Normalized, WordTolerance(page));
    }

    [Fact]
    public async Task LandscapePage_IsNormalisedByItsOwnDimensions()
    {
        var page = await ExtractSinglePageAsync(builder => builder.AddPage(842, 595).Image(421, 297.5, 84.2, 59.5));

        var image = Assert.Single(page.Graphics.Images).Normalized!;
        Assert.Equal(0.5, image.X, Precision);
        Assert.Equal(0.4, image.Y, Precision);
        Assert.Equal(0.1, image.Width, Precision);
        Assert.Equal(0.1, image.Height, Precision);
    }

    [Fact]
    public async Task ImageOutsideTheCropBox_IsKeptRawButHasNoNormalisedBox()
    {
        var page = await ExtractSinglePageAsync(builder => builder.AddPage().WithCropBox(0, 0, 300, 300).Image(400, 400, 100, 100));

        var image = Assert.Single(page.Graphics.Images);
        Assert.Null(image.Normalized);
        Assert.Equal(400, image.X, Precision);
    }

    [Fact]
    public async Task ImagePartlyOffPage_IsClipped()
    {
        var page = await ExtractSinglePageAsync(builder => builder.AddPage().Image(-50, -50, 100, 100));

        var normalized = Assert.Single(page.Graphics.Images).Normalized!;
        Assert.True(normalized.IsClipped);
        Assert.Equal(0, normalized.X, Precision);
        Assert.Equal(50 / 595.0, normalized.Width, Precision);
    }

    [Fact]
    public async Task RotatedWord_RawBoxIsTheEnvelopeOfTheRotatedRectangle()
    {
        // Phase 1 regression fix: on a 90° page PdfPig reports Left > Right; X must be the minimum.
        var page = await ExtractSinglePageAsync(builder => builder.AddPage().WithRotation(90).Text(WordText, 100, 700));

        var word = Assert.Single(page.Words);
        Assert.Equal(700, word.X, 1); // baseline at user y = 700 becomes visible x = 700
        Assert.InRange(word.Width, 5, 12); // the glyph height
        Assert.InRange(word.Height, 25, 60); // the word length
    }

    [Fact]
    public async Task UnrotatedPage_RawCoordinatesAreUnchangedFromPhase1()
    {
        var page = await ExtractSinglePageAsync(builder => builder.AddPage().Text(WordText, 100, 700));

        var word = Assert.Single(page.Words);
        Assert.Equal(100, word.X, 1);
        Assert.Equal(700, word.Y, 1);
        Assert.Equal(1 - (word.Top / 842), word.Normalized!.Y, Precision);
        Assert.Equal(word.X / 595, word.Normalized.X, Precision);
    }

    public void Dispose() => _directory.Dispose();

    private async Task<SourceRectangle> ReferenceWordAsync(Action<RawPdfPage> draw, double width, double height)
    {
        var page = await ExtractSinglePageAsync(builder => draw(builder.AddPage(width, height)));
        var word = Assert.Single(page.Words);
        return new SourceRectangle(word.X, word.Y, word.Width, word.Height);
    }

    private async Task<ExtractedPage> ExtractSinglePageAsync(Action<RawPdfBuilder> configure)
    {
        var builder = new RawPdfBuilder();
        configure(builder);
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", builder.Build());

        var document = await TestComponents.CreateExtractor().ExtractAsync(path, CancellationToken);
        return Assert.Single(document.Pages);
    }

    private NormalizedBoundingBox Normalize(SourceRectangle rectangle, CoordinateFrame frame) =>
        _normalizer.Normalize(rectangle, frame) ?? throw new InvalidOperationException("Expected a visible box.");

    /// <summary>
    /// Word boxes are compared within 1 pt. On 90/270° pages PdfPig measures glyph boxes from the ink edge (the
    /// glyph's side bearing, about 0.5 pt for Helvetica "C" at 12 pt) instead of the glyph origin. That is a
    /// glyph-metric difference, not a coordinate-system difference. Images have no glyph metrics and are compared exactly.
    /// </summary>
    private static double WordTolerance(ExtractedPage page) => WordTolerancePoints / Math.Min(page.Width, page.Height);

    private const double WordTolerancePoints = 1.0;

    private static void AssertSameBox(NormalizedBoundingBox expected, NormalizedBoundingBox? actual, double tolerance = 1e-6)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.X, actual.X, tolerance);
        Assert.Equal(expected.Y, actual.Y, tolerance);
        Assert.Equal(expected.Width, actual.Width, tolerance);
        Assert.Equal(expected.Height, actual.Height, tolerance);
    }
}
