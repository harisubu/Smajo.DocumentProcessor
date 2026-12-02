using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Ocr;
using Smajo.Epicor.POProcessor.Infrastructure.Rendering;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

/// <summary>
/// Runs the <b>real</b> local Tesseract engine on synthetic images rendered by PDFium. Assertions are deliberately
/// tolerant (contains, ranges) because recognition can differ slightly between engine versions and models.
/// Skipped with an explicit reason when <c>POPROCESSOR_TEST_TESSDATA</c> is not set.
/// </summary>
[Collection(NativeCollection.Name)]
public sealed class TesseractOcrEngineTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PurchaseOrderImage_RecognisesNumbersNamesDatesAndAmounts()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var words = await RecognizeAsync(engine, SyntheticDocuments.PurchaseOrderPdf());
        var texts = words.Select(word => word.Text).ToList();

        Assert.Contains(SyntheticDocuments.PoNumber, texts);
        Assert.Contains("Northwind", texts);
        Assert.Contains("Traders", texts);
        Assert.Contains(SyntheticDocuments.OrderDate, texts);
        Assert.Contains(SyntheticDocuments.Total, texts);
        Assert.Contains("PURCHASE", texts);
    }

    [Fact]
    public async Task TableContent_KeepsEveryCellIncludingRepeatedValues()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var texts = (await RecognizeAsync(engine, SyntheticDocuments.PurchaseOrderPdf())).Select(word => word.Text).ToList();

        Assert.Contains("1001", texts);
        Assert.Contains("1002", texts);
        Assert.Contains("1003", texts);
        Assert.Contains("12.50", texts);
        Assert.Equal(2, texts.Count(text => text == "100"));
    }

    [Fact]
    public async Task DifferentFontSizes_AreRecognised()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var texts = (await RecognizeAsync(engine, SyntheticDocuments.PurchaseOrderPdf())).Select(word => word.Text).ToList();

        Assert.Contains("ORDER", texts); // 24 pt
        Assert.Contains("terms", texts); // 8 pt
    }

    [Fact]
    public async Task Words_HaveBoundingBoxesInsideTheImageAndConfidence()
    {
        using var engine = TestComponents.CreateOcrEngine();
        using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf());
        var result = await engine.RecognizeAsync(image, CancellationToken);

        Assert.Equal("eng", result.Languages);
        Assert.NotEmpty(result.Words);
        Assert.All(result.Words, word =>
        {
            Assert.True(word.Bounds.Width > 0 && word.Bounds.Height > 0);
            Assert.True(word.Bounds.Right <= image.PixelWidth && word.Bounds.Bottom <= image.PixelHeight);
            Assert.NotNull(word.Confidence);
            Assert.InRange(word.Confidence!.Value, 0, 1);
        });

        // Clean synthetic text is recognised with high engine confidence.
        Assert.True(result.Words.Average(word => word.Confidence!.Value) > 0.85);

        // The PO number was drawn at x = 60..~240 pt, baseline 120 pt from the top, at 300 DPI (4.17 px/pt).
        var poNumber = Assert.Single(result.Words, word => word.Text == SyntheticDocuments.PoNumber);
        Assert.InRange(poNumber.Bounds.Top, 105 * 300 / 72, 120 * 300 / 72);
        Assert.InRange(poNumber.Bounds.Bottom, 115 * 300 / 72, 125 * 300 / 72);
    }

    [Fact]
    public async Task Words_AreReturnedInReadingOrder()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var words = await RecognizeAsync(engine, SyntheticDocuments.PurchaseOrderPdf());

        int Line(string text) => words.First(word => word.Text == text).LineIndex;

        Assert.True(Line("PURCHASE") < Line(SyntheticDocuments.PoNumber));
        Assert.True(Line(SyntheticDocuments.PoNumber) < Line("Northwind"));
        Assert.True(Line("Northwind") < Line(SyntheticDocuments.OrderDate));
        Assert.Equal(Line("Northwind"), Line("Traders"));

        // Within a line, words come left to right.
        var customerLine = words.Where(word => word.LineIndex == Line("Northwind")).ToList();
        Assert.Equal(customerLine.OrderBy(word => word.Bounds.Left).ToList(), customerLine);

        // Engine order is monotonic in line index.
        Assert.Equal(words.Select(word => word.LineIndex).Order().ToList(), words.Select(word => word.LineIndex).ToList());
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task RotatedPage_IsRenderedUprightAndRecognised(int rotation)
    {
        using var engine = TestComponents.CreateOcrEngine();
        var texts = (await RecognizeAsync(engine, SyntheticDocuments.PurchaseOrderPdf(rotation))).Select(word => word.Text).ToList();

        Assert.Contains(SyntheticDocuments.PoNumber, texts);
        Assert.Contains(SyntheticDocuments.Total, texts);
    }

    [Fact]
    public async Task Bgra32Image_IsAccepted()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var path = _directory.WriteFile("bgra.pdf", SyntheticDocuments.PurchaseOrderPdf());
        using var session = await TestComponents.CreateRenderer(options => options.PixelFormat = RasterPixelFormat.Bgra32).OpenAsync(path, CancellationToken);
        using var image = await session.RenderPageAsync(1, CancellationToken);

        var result = await engine.RecognizeAsync(image, CancellationToken);

        Assert.Contains(result.Words, word => word.Text == SyntheticDocuments.PoNumber);
    }

    [Fact]
    public async Task BlankImage_ReturnsNoWords()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var builder = new RawPdfBuilder();
        builder.AddPage();

        var words = await RecognizeAsync(engine, builder.Build());

        Assert.Empty(words);
    }

    [Fact]
    public async Task InvalidImage_IsRejected()
    {
        using var engine = TestComponents.CreateOcrEngine();
        using var image = new TruncatedImage();

        var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => engine.RecognizeAsync(image, CancellationToken));

        Assert.Equal(OcrErrorCode.InvalidImage, exception.Error);
    }

    [Fact]
    public async Task MissingLanguageData_FailsWithLanguageDataMissing()
    {
        var emptyDirectory = Directory.CreateDirectory(Path.Combine(_directory.Path, "empty-tessdata")).FullName;
        OcrTestEnvironment.RequireTessData();
        using var engine = TestComponents.CreateOcrEngine(options => options.DataPath = emptyDirectory);
        using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf(), dpi: 72);

        var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => engine.RecognizeAsync(image, CancellationToken));

        Assert.Equal(OcrErrorCode.LanguageDataMissing, exception.Error);
        Assert.True(exception.IsEnvironmentError);
    }

    /// <summary>
    /// Regression: Tesseract opens language data with ANSI (not UTF-8) paths on Windows. A path the validator accepts
    /// must really initialise; a path that cannot be represented must be rejected at startup instead of failing every
    /// request at runtime.
    /// </summary>
    [Theory]
    [InlineData("tessdätä")] // representable in the common Western ANSI code page 1252
    [InlineData("tessdata 測試")] // not representable in code page 1252
    public async Task NonAsciiDataPath_IsEitherUsableOrRejectedAtStartup(string name)
    {
        var source = OcrTestEnvironment.RequireTessData();
        var directory = Directory.CreateDirectory(Path.Combine(_directory.Path, name)).FullName;
        File.Copy(Path.Combine(source, "eng.traineddata"), Path.Combine(directory, "eng.traineddata"));
        var options = new TesseractOptions { DataPath = directory };

        var validation = new OcrEnvironmentValidator(Options.Create(new OcrProcessingOptions())).Validate(null, options);
        using var engine = TestComponents.CreateOcrEngine(configure => configure.DataPath = directory);
        using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf(), dpi: 150);

        if (validation.Succeeded)
        {
            var result = await engine.RecognizeAsync(image, CancellationToken);
            Assert.Contains(result.Words, word => word.Text == SyntheticDocuments.PoNumber);
        }
        else
        {
            Assert.Contains("ASCII", validation.FailureMessage);
            var exception = await Assert.ThrowsAsync<OcrProcessingException>(() => engine.RecognizeAsync(image, CancellationToken));
            Assert.Equal(OcrErrorCode.LanguageDataMissing, exception.Error);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"'{name}': {(validation.Succeeded ? "usable" : "rejected at startup")}");
    }

    [Fact]
    public async Task CancelledToken_StopsRecognition()
    {
        using var engine = TestComponents.CreateOcrEngine();
        using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RecognizeAsync(image, cancellation.Token));
    }

    [Fact]
    public async Task CancellationDuringRecognition_StopsTheEngine()
    {
        using var engine = TestComponents.CreateOcrEngine();
        using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        // Either the engine notices the cancellation through its monitor callback, or (on a very fast machine)
        // it finishes first; it must never hang or return a partial result silently.
        try
        {
            var result = await engine.RecognizeAsync(image, cancellation.Token);
            Assert.NotEmpty(result.Words);
        }
        catch (OperationCanceledException)
        {
        }

        // The engine stays usable afterwards.
        var again = await engine.RecognizeAsync(image, CancellationToken);
        Assert.Contains(again.Words, word => word.Text == SyntheticDocuments.PoNumber);
    }

    [Fact]
    public async Task ExceededPageTimeout_FailsWithTimeout()
    {
        var options = new TesseractOptions { DataPath = OcrTestEnvironment.RequireTessData() };
        using var engine = TesseractEngine.Create(TesseractLibrary.GetOrLoad(null), options);
        using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf());

        var exception = Assert.Throws<OcrProcessingException>(() => engine.Recognize(image, TimeSpan.Zero, CancellationToken));

        Assert.Equal(OcrErrorCode.Timeout, exception.Error);
    }

    [Fact]
    public async Task RepeatedRecognition_ReusesOneEngineAndReleasesItOnDispose()
    {
        using (var engine = TestComponents.CreateOcrEngine(maxConcurrentPages: 1))
        {
            using var image = await RenderAsync(SyntheticDocuments.PurchaseOrderPdf(), dpi: 150);
            for (var iteration = 0; iteration < 5; iteration++)
            {
                await engine.RecognizeAsync(image, CancellationToken);
                Assert.Equal(1, TesseractOcrEngine.LiveEngineCount);
            }
        }

        Assert.Equal(0, TesseractOcrEngine.LiveEngineCount);
    }

    [Theory]
    [InlineData("eng", true)]
    [InlineData("eng+zzz", false)] // second language not installed
    [InlineData("../eng", false)] // not a language code
    [InlineData("", false)]
    public void LanguageConfiguration_IsValidatedAgainstInstalledData(string languages, bool valid)
    {
        var validator = new OcrEnvironmentValidator(Options.Create(new OcrProcessingOptions()));

        var result = validator.Validate(null, new TesseractOptions { DataPath = OcrTestEnvironment.RequireTessData(), Languages = languages });

        Assert.Equal(valid, result.Succeeded);
        if (languages == "eng+zzz")
        {
            Assert.Contains("zzz.traineddata", result.FailureMessage);
        }
    }

    [Fact]
    public void MissingDataDirectory_FailsValidation_UnlessOcrIsDisabled()
    {
        var options = new TesseractOptions { DataPath = Path.Combine(_directory.Path, "does-not-exist") };

        var enabled = new OcrEnvironmentValidator(Options.Create(new OcrProcessingOptions { Enabled = true })).Validate(null, options);
        var disabled = new OcrEnvironmentValidator(Options.Create(new OcrProcessingOptions { Enabled = false })).Validate(null, options);

        Assert.False(enabled.Succeeded);
        Assert.Contains("Tesseract:DataPath", enabled.FailureMessage);
        Assert.True(disabled.Succeeded);
    }

    [Fact]
    public void DataDirectoryWithoutEnglishLanguageData_FailsValidation_WithAClearMessage()
    {
        // Phase 7a: the language data is provisioned outside Git; an empty data directory (for example an unpopulated
        // container volume) must stop the host with a message that names the missing file.
        var options = new TesseractOptions { DataPath = _directory.Path, Languages = "eng" };

        var result = new OcrEnvironmentValidator(Options.Create(new OcrProcessingOptions { Enabled = true })).Validate(null, options);

        Assert.False(result.Succeeded);
        Assert.Contains("Tesseract language data 'eng.traineddata' is missing from Tesseract:DataPath", result.FailureMessage, StringComparison.Ordinal);
        Assert.Contains("never downloaded automatically", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void DeployedNativeLibraries_ArePresentInTheOutput()
    {
        var validator = new OcrEnvironmentValidator(Options.Create(new OcrProcessingOptions()));

        Assert.True(validator.Validate(null, new PdfiumOptions()).Succeeded);
        Assert.True(validator.Validate(null, new PdfiumOptions { NativeLibraryPath = _directory.Path }).Failed);
    }

    public void Dispose() => _directory.Dispose();

    private async Task<IReadOnlyList<OcrRecognizedWord>> RecognizeAsync(IOcrEngine engine, byte[] pdf, int dpi = 300)
    {
        using var image = await RenderAsync(pdf, dpi);
        return (await engine.RecognizeAsync(image, CancellationToken)).Words;
    }

    private async Task<RenderedPageImage> RenderAsync(byte[] pdf, int dpi = 300)
    {
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", pdf);
        using var session = await TestComponents.CreateRenderer(options => options.Dpi = dpi).OpenAsync(path, CancellationToken);
        return await session.RenderPageAsync(1, CancellationToken);
    }

    /// <summary>An image whose buffer is smaller than its declared size.</summary>
    private sealed class TruncatedImage() : RenderedPageImage(1, 100, 100, 100, RasterPixelFormat.Gray8, 300, 24, 24)
    {
        private readonly byte[] _pixels = new byte[10];

        public override ReadOnlySpan<byte> Pixels => _pixels;

        protected override void Dispose(bool disposing)
        {
        }
    }
}
