using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.Infrastructure.Rendering;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

/// <summary>
/// Real PDFium rendering of synthetic PDFs: sizes, DPI, rotations, page boxes, limits, errors, cancellation and disposal.
/// </summary>
/// <remarks>
/// Position checks draw a filled black rectangle at a known user-space position and compare the rendered dark-pixel
/// box with the Phase 2 normalisation of that rectangle (frame = CropBox + /Rotate). Agreement proves that PDFium
/// renders the same visible page, in the same orientation, as the PdfPig coordinate conventions describe.
/// Tolerance: 2 pixels plus 1 pixel of anti-aliasing at each edge.
/// </remarks>
[Collection(NativeCollection.Name)]
public sealed class PdfiumPageRendererTests : IDisposable
{
    private const double A4Width = 595;
    private const double A4Height = 842;

    private readonly TemporaryDirectory _directory = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(300, 2479, 3508)]
    [InlineData(150, 1239, 1754)]
    [InlineData(72, 595, 842)]
    public async Task DigitalPage_RendersAtTheConfiguredDpi(int dpi, int expectedWidth, int expectedHeight)
    {
        var pdf = TestPdfFactory.SamplePurchaseOrder();

        using var image = await RenderAsync(pdf, options => options.Dpi = dpi);

        Assert.Equal(expectedWidth, image.PixelWidth);
        Assert.Equal(expectedHeight, image.PixelHeight);
        Assert.Equal(dpi, image.Dpi, 6);
        Assert.Equal(RasterPixelFormat.Gray8, image.Format);
        Assert.Equal(A4Width, image.PageWidthInPoints, 3);
        Assert.Equal(A4Height, image.PageHeightInPoints, 3);
        Assert.True(image.Stride >= image.PixelWidth && image.Stride % 4 == 0);

        // Text was drawn near the top (y = 690..776 pt of 842): ink must be there and nowhere near the bottom.
        var ink = Assert.IsType<PixelBoundingBox>(RasterInspection.DarkBounds(image));
        Assert.InRange((double)ink.Top / image.PixelHeight, 0.05, 0.12);
        Assert.InRange((double)ink.Bottom / image.PixelHeight, 0.12, 0.22);
    }

    [Fact]
    public async Task LandscapePage_RendersWiderThanTall()
    {
        var builder = new RawPdfBuilder();
        builder.AddPage(A4Height, A4Width).FilledRectangle(100, 100, 50, 50);

        using var image = await RenderAsync(builder.Build(), options => options.Dpi = 150);

        Assert.Equal(1754, image.PixelWidth);
        Assert.Equal(1239, image.PixelHeight);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task RotatedPage_IsRenderedUprightAndMatchesNormalisedCoordinates(int rotation)
    {
        var target = new SourceRectangle(50, 700, 120, 60);
        var builder = new RawPdfBuilder();
        builder.AddPage().WithRotation(rotation).FilledRectangle(target.X, target.Y, target.Width, target.Height);

        using var image = await RenderAsync(builder.Build(), options => options.Dpi = 150);

        var swapped = rotation is 90 or 270;
        Assert.Equal(swapped ? A4Height : A4Width, image.PageWidthInPoints, 3);
        Assert.Equal(swapped ? A4Width : A4Height, image.PageHeightInPoints, 3);
        Assert.Equal(swapped ? 1754 : 1239, image.PixelWidth);

        var expected = Normalize(target, new PageBox(0, 0, A4Width, A4Height), rotation);
        AssertRenderedAt(expected, image);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task NonZeroMediaAndCropBoxOrigin_RendersTheVisibleCropBox(int rotation)
    {
        var cropBox = new PageBox(150, 250, 650, 950);
        var target = new SourceRectangle(200, 800, 100, 60);
        var builder = new RawPdfBuilder();
        builder.AddPage()
            .WithMediaBox(100, 200, 800, 1100)
            .WithCropBox(cropBox.X0, cropBox.Y0, cropBox.X1, cropBox.Y1)
            .WithRotation(rotation)
            .FilledRectangle(target.X, target.Y, target.Width, target.Height);

        using var image = await RenderAsync(builder.Build(), options => options.Dpi = 144);

        var swapped = rotation is 90 or 270;
        Assert.Equal(swapped ? cropBox.Height : cropBox.Width, image.PageWidthInPoints, 3);
        Assert.Equal(swapped ? cropBox.Width : cropBox.Height, image.PageHeightInPoints, 3);
        AssertRenderedAt(Normalize(target, cropBox, rotation), image);
    }

    [Fact]
    public async Task FullPageScannedImage_IsRendered()
    {
        // A synthetic 200 DPI "scan" with a dark block at a known position.
        var raster = new GrayRaster(400, 600, Enumerable.Repeat((byte)255, 400 * 600).ToArray());
        for (var y = 100; y < 200; y++)
        {
            Array.Fill(raster.Pixels, (byte)0, (y * 400) + 50, 100);
        }

        var builder = new RawPdfBuilder();
        builder.AddPage(400, 600).FullPageScan(raster);

        using var image = await RenderAsync(builder.Build(), options => options.Dpi = 72);

        var ink = Assert.IsType<PixelBoundingBox>(RasterInspection.DarkBounds(image));
        Assert.InRange(ink.Left, 48, 52);
        Assert.InRange(ink.Top, 98, 102);
        Assert.InRange(ink.Width, 98, 103);
        Assert.InRange(ink.Height, 98, 103);
    }

    [Fact]
    public async Task Bgra32Format_UsesFourBytesPerPixel()
    {
        using var image = await RenderAsync(TestPdfFactory.SamplePurchaseOrder(), options =>
        {
            options.Dpi = 72;
            options.PixelFormat = RasterPixelFormat.Bgra32;
        });

        Assert.Equal(RasterPixelFormat.Bgra32, image.Format);
        Assert.Equal(image.PixelWidth * 4, image.Stride);
        Assert.Equal(image.Stride * image.PixelHeight, image.Pixels.Length);
    }

    [Fact]
    public async Task OversizedPage_IsRenderedAtReducedDpiWithinTheLimits()
    {
        var builder = new RawPdfBuilder();
        builder.AddPage(5000, 5000).FilledRectangle(0, 0, 100, 100);

        using var image = await RenderAsync(builder.Build(), options =>
        {
            options.MinimumDpi = 72;
            options.MaxPageWidthPixels = 6000;
            options.MaxPageHeightPixels = 6000;
            options.MaxPixelsPerPage = 25_000_000;
        });

        Assert.True(image.Dpi < 300 && image.Dpi >= 72, $"DPI {image.Dpi}");
        Assert.True(image.PixelWidth <= 6000 && image.PixelHeight <= 6000);
        Assert.True((long)image.PixelWidth * image.PixelHeight <= 25_000_000);
    }

    [Fact]
    public async Task PageExceedingTheLimitsAtMinimumDpi_IsRejected()
    {
        var builder = new RawPdfBuilder();
        builder.AddPage(14_400, 14_400);

        var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => RenderAsync(builder.Build()));

        Assert.Equal(OcrErrorCode.PageTooLarge, exception.Error);
        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task InvalidPageNumber_IsRejected(int pageNumber)
    {
        var path = _directory.WriteFile("doc.pdf", TestPdfFactory.SamplePurchaseOrder());
        using var session = await TestComponents.CreateRenderer().OpenAsync(path, CancellationToken);

        var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => session.RenderPageAsync(pageNumber, CancellationToken));

        Assert.Equal(1, session.PageCount);
        Assert.Equal(OcrErrorCode.InvalidPageNumber, exception.Error);
    }

    [Fact]
    public async Task NonAsciiDirectory_IsSupported()
    {
        // Temporary directories can contain non-ASCII characters (for example user profile names).
        var directory = Directory.CreateDirectory(Path.Combine(_directory.Path, "Prüfung äöü 測試 €")).FullName;
        var path = Path.Combine(directory, "döcument.pdf");
        await File.WriteAllBytesAsync(path, TestPdfFactory.SamplePurchaseOrder(), CancellationToken);

        using var session = await TestComponents.CreateRenderer(options => options.Dpi = 72).OpenAsync(path, CancellationToken);
        using var image = await session.RenderPageAsync(1, CancellationToken);

        Assert.Equal(595, image.PixelWidth);
    }

    [Fact]
    public async Task InvalidPdf_FailsToOpenWithRenderingFailed()
    {
        var path = _directory.WriteFile("broken.pdf", TestPdfFactory.Corrupted());

        var exception = await Assert.ThrowsAsync<OcrProcessingException>(
            () => TestComponents.CreateRenderer().OpenAsync(path, CancellationToken));

        Assert.Equal(OcrErrorCode.RenderingFailed, exception.Error);
        Assert.Equal(0, PdfiumLibrary.LiveHandles.Documents);
    }

    [Fact]
    public async Task CancelledToken_StopsRendering()
    {
        var path = _directory.WriteFile("doc.pdf", TestPdfFactory.SamplePurchaseOrder());
        using var session = await TestComponents.CreateRenderer().OpenAsync(path, CancellationToken);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.RenderPageAsync(1, cancellation.Token));
        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
    }

    [Fact]
    public async Task RepeatedRendering_ReleasesAllNativeResources()
    {
        var path = _directory.WriteFile("doc.pdf", TestPdfFactory.SamplePurchaseOrder());
        var renderer = TestComponents.CreateRenderer(options => options.Dpi = 150);
        RenderedPageImage? last = null;

        for (var iteration = 0; iteration < 20; iteration++)
        {
            using var session = await renderer.OpenAsync(path, CancellationToken);
            last = await session.RenderPageAsync(1, CancellationToken);
            Assert.Equal(1, NativeRenderedPageImage.LiveImages);
            last.Dispose();
        }

        Assert.Equal((0, 0, 0), PdfiumLibrary.LiveHandles);
        Assert.Equal(0, NativeRenderedPageImage.LiveImages);
        Assert.Throws<ObjectDisposedException>(() => last!.Pixels.Length);
    }

    public void Dispose() => _directory.Dispose();

    private static NormalizedBoundingBox Normalize(SourceRectangle rectangle, PageBox referenceBox, int rotation) =>
        new PageCoordinateNormalizer().Normalize(rectangle, CoordinateFrame.PdfUserSpace(referenceBox, PageRotation.FromDegrees(rotation)))!;

    private static void AssertRenderedAt(NormalizedBoundingBox expected, RenderedPageImage image)
    {
        var ink = Assert.IsType<PixelBoundingBox>(RasterInspection.DarkBounds(image));
        var tolerance = 3d;
        Assert.InRange(ink.Left, (expected.X * image.PixelWidth) - tolerance, (expected.X * image.PixelWidth) + tolerance);
        Assert.InRange(ink.Top, (expected.Y * image.PixelHeight) - tolerance, (expected.Y * image.PixelHeight) + tolerance);
        Assert.InRange(ink.Right, (expected.Right * image.PixelWidth) - tolerance, (expected.Right * image.PixelWidth) + tolerance);
        Assert.InRange(ink.Bottom, (expected.Bottom * image.PixelHeight) - tolerance, (expected.Bottom * image.PixelHeight) + tolerance);
    }

    private async Task<RenderedPageImage> RenderAsync(byte[] pdf, Action<Smajo.Epicor.POProcessor.Application.Rendering.PageRenderingOptions>? configure = null)
    {
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", pdf);
        using var session = await TestComponents.CreateRenderer(configure).OpenAsync(path, CancellationToken);
        return await session.RenderPageAsync(1, CancellationToken);
    }
}
