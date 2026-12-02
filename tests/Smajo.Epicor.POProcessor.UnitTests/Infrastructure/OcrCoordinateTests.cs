using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

/// <summary>
/// Verifies that OCR words (PDFium raster → Tesseract → <see cref="OcrWordMapper"/>) and PdfPig words describe the
/// <b>same physical positions</b> in the Phase 2 normalised space, for all four rotations and several DPI values.
/// </summary>
/// <remarks>
/// <para>
/// The same synthetic page is extracted with PdfPig and recognised with OCR; each anchor word is compared.
/// Documented tolerances (fractions of the displayed page):
/// </para>
/// <list type="bullet">
/// <item>Left/right edges: <see cref="HorizontalTolerance"/> (0.006 ≈ 3.6 pt on A4 width). Differences come from glyph side bearings and pixel rounding.</item>
/// <item>
/// Vertical centre: <see cref="VerticalTolerance"/> (0.008 ≈ 6.7 pt on A4 height). PdfPig boxes span the font's glyph
/// boxes while OCR boxes span the actual ink, so the two box heights legitimately differ by a few points.
/// </item>
/// </list>
/// </remarks>
[Collection(NativeCollection.Name)]
public sealed class OcrCoordinateTests : IDisposable
{
    private const double HorizontalTolerance = 0.006;
    private const double VerticalTolerance = 0.008;
    private const double CrossDpiTolerance = 0.003;

    private static readonly string[] AnchorWords = [SyntheticDocuments.PoNumber, "Northwind", SyntheticDocuments.OrderDate, "1003", SyntheticDocuments.Total];

    private readonly TemporaryDirectory _directory = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public static TheoryData<int, int> RotationsAndDpi()
    {
        var data = new TheoryData<int, int>();
        foreach (var rotation in new[] { 0, 90, 180, 270 })
        {
            foreach (var dpi in new[] { 150, 300 })
            {
                data.Add(rotation, dpi);
            }
        }

        data.Add(0, 200);
        return data;
    }

    [Theory]
    [MemberData(nameof(RotationsAndDpi))]
    public async Task OcrAndPdfText_UseTheSameNormalisedCoordinates(int rotation, int dpi)
    {
        var pdf = SyntheticDocuments.PurchaseOrderPdf(rotation);
        var pdfPage = await ExtractPageAsync(pdf);
        var ocrWords = await OcrAsync(pdf, pdfPage, dpi);
        double maxHorizontal = 0, maxVertical = 0;

        foreach (var text in AnchorWords)
        {
            var expected = Assert.Single(pdfPage.Words, word => word.Text == text).Normalized!;
            var actual = Assert.Single(ocrWords, word => word.Text == text).Normalized!;

            AssertClose(expected.X, actual.X, HorizontalTolerance, text, "left");
            AssertClose(expected.Right, actual.Right, HorizontalTolerance, text, "right");
            AssertClose(expected.Y + (expected.Height / 2), actual.Y + (actual.Height / 2), VerticalTolerance, text, "vertical centre");

            maxHorizontal = Math.Max(maxHorizontal, Math.Max(Math.Abs(expected.X - actual.X), Math.Abs(expected.Right - actual.Right)));
            maxVertical = Math.Max(maxVertical, Math.Abs(expected.Y + (expected.Height / 2) - actual.Y - (actual.Height / 2)));
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"rotation {rotation}, {dpi} DPI: max horizontal difference {maxHorizontal:F4}, max vertical-centre difference {maxVertical:F4}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public async Task OcrWords_AlsoMatchInVisiblePagePoints(int rotation)
    {
        var pdf = SyntheticDocuments.PurchaseOrderPdf(rotation);
        var pdfPage = await ExtractPageAsync(pdf);
        var ocrWords = await OcrAsync(pdf, pdfPage, 300);

        var expected = Assert.Single(pdfPage.Words, word => word.Text == SyntheticDocuments.PoNumber);
        var actual = Assert.Single(ocrWords, word => word.Text == SyntheticDocuments.PoNumber);

        // Same bottom-left, Y-up point space as PdfPig words.
        Assert.InRange(actual.X, expected.X - 3, expected.X + 3);
        Assert.InRange(actual.Right, expected.Right - 3, expected.Right + 3);
        Assert.InRange(actual.Y + (actual.Height / 2), expected.Y + (expected.Height / 2) - 5, expected.Y + (expected.Height / 2) + 5);
        Assert.Equal(ExtractionMethod.Ocr, actual.ExtractionMethod);
        Assert.NotNull(actual.PixelBounds);
    }

    [Fact]
    public async Task OcrCoordinates_AreIndependentOfDpi()
    {
        var pdf = SyntheticDocuments.PurchaseOrderPdf(90);
        var pdfPage = await ExtractPageAsync(pdf);
        var low = await OcrAsync(pdf, pdfPage, 150);
        var high = await OcrAsync(pdf, pdfPage, 300);

        foreach (var text in AnchorWords)
        {
            var a = Assert.Single(low, word => word.Text == text).Normalized!;
            var b = Assert.Single(high, word => word.Text == text).Normalized!;
            AssertClose(a.X, b.X, CrossDpiTolerance, text, "left");
            AssertClose(a.Y, b.Y, CrossDpiTolerance, text, "top");
            AssertClose(a.Right, b.Right, CrossDpiTolerance, text, "right");
            AssertClose(a.Bottom, b.Bottom, CrossDpiTolerance, text, "bottom");
        }
    }

    public void Dispose() => _directory.Dispose();

    private static void AssertClose(double expected, double actual, double tolerance, string word, string edge) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"'{word}' {edge}: PdfPig {expected:F4}, OCR {actual:F4}, difference {Math.Abs(expected - actual):F4} > {tolerance}");

    private async Task<ExtractedPage> ExtractPageAsync(byte[] pdf)
    {
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", pdf);
        var document = await TestComponents.CreateExtractor().ExtractAsync(path, CancellationToken);
        return Assert.Single(document.Pages);
    }

    private async Task<IReadOnlyList<ExtractedWord>> OcrAsync(byte[] pdf, ExtractedPage page, int dpi)
    {
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", pdf);
        using var engine = TestComponents.CreateOcrEngine();
        using var session = await TestComponents.CreateRenderer(options => options.Dpi = dpi).OpenAsync(path, CancellationToken);
        using var image = await session.RenderPageAsync(1, CancellationToken);
        var result = await engine.RecognizeAsync(image, CancellationToken);
        return new OcrWordMapper(new PageCoordinateNormalizer()).Map(result.Words, image.PixelWidth, image.PixelHeight, page.Geometry);
    }
}
