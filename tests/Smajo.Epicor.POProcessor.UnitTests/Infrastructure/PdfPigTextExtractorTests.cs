using Microsoft.Extensions.Logging.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Infrastructure.Pdf;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

public sealed class PdfPigTextExtractorTests : IDisposable
{
    private const double CoordinateTolerance = 1.0;

    private readonly TemporaryDirectory _directory = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ExtractAsync_DigitalPdf_ReturnsPageTextAndWords()
    {
        var path = _directory.WriteFile("po.pdf", TestPdfFactory.SamplePurchaseOrder());

        var document = await CreateExtractor().ExtractAsync(path, CancellationToken);

        Assert.Equal(1, document.PageCount);
        Assert.Equal(ExtractionMethod.PdfText, document.ExtractionMethod);
        Assert.True(document.HasExtractableText);

        var page = Assert.Single(document.Pages);
        Assert.Equal(1, page.PageNumber);
        Assert.Equal(ExtractionMethod.PdfText, page.ExtractionMethod);
        Assert.Contains("PURCHASE ORDER", page.Text);
        Assert.Contains("PO Number: TEST-0001", page.Text);
        Assert.Contains(page.Words, word => word.Text == "TEST-0001");
        Assert.All(page.Words, word => Assert.Null(word.Confidence));
    }

    [Fact]
    public async Task ExtractAsync_MultiPagePdf_ExtractsEveryPageInOrder()
    {
        var pdf = TestPdfFactory.Create(
            [new TestText("First page", 72, 700)],
            [new TestText("Second page", 72, 700)],
            [new TestText("Third page", 72, 700)]);
        var path = _directory.WriteFile("multi.pdf", pdf);

        var document = await CreateExtractor().ExtractAsync(path, CancellationToken);

        Assert.Equal(3, document.PageCount);
        Assert.Equal([1, 2, 3], document.Pages.Select(page => page.PageNumber));
        Assert.Equal(["First page", "Second page", "Third page"], document.Pages.Select(page => page.Text));
    }

    [Fact]
    public async Task ExtractAsync_WordCoordinates_AreInPdfUserSpaceWithBottomLeftOrigin()
    {
        const double baselineX = 100;
        const double baselineY = 700;
        var path = _directory.WriteFile("coords.pdf", TestPdfFactory.Create([new TestText("Invoice", baselineX, baselineY)]));

        var document = await CreateExtractor().ExtractAsync(path, CancellationToken);

        var page = Assert.Single(document.Pages);
        Assert.Equal(TestPdfFactory.A4Width, page.Width, CoordinateTolerance);
        Assert.Equal(TestPdfFactory.A4Height, page.Height, CoordinateTolerance);

        var word = Assert.Single(page.Words);
        Assert.Equal("Invoice", word.Text);
        Assert.Equal(baselineX, word.X, CoordinateTolerance);

        // "Invoice" has no descenders, so the box bottom sits at the baseline and the box rises above it.
        Assert.Equal(baselineY, word.Y, CoordinateTolerance);
        Assert.InRange(word.Height, TestPdfFactory.DefaultFontSize * 0.5, TestPdfFactory.DefaultFontSize * 1.2);
        Assert.InRange(word.Width, TestPdfFactory.DefaultFontSize, TestPdfFactory.DefaultFontSize * 5);
        Assert.True(word.Top > word.Y, "Y must grow upwards (bottom-left origin).");
    }

    [Fact]
    public async Task ExtractAsync_WordsOnSeparateLines_HigherWordHasLargerY()
    {
        var path = _directory.WriteFile("lines.pdf", TestPdfFactory.Create(
        [
            new TestText("Top", 72, 800),
            new TestText("Bottom", 72, 100),
        ]));

        var document = await CreateExtractor().ExtractAsync(path, CancellationToken);

        var words = document.Pages[0].Words;
        var top = Assert.Single(words, word => word.Text == "Top");
        var bottom = Assert.Single(words, word => word.Text == "Bottom");
        Assert.True(top.Y > bottom.Y);
    }

    [Fact]
    public async Task ExtractAsync_TextWrittenOutOfOrder_ReturnsTopToBottomLeftToRightReadingOrder()
    {
        // Content-stream order deliberately differs from visual order.
        // "World" starts one Helvetica space (~3.3pt at 12pt) after "Hello" (~27.3pt wide).
        var path = _directory.WriteFile("order.pdf", TestPdfFactory.Create(
        [
            new TestText("Total: 100.00", 72, 300),
            new TestText("World", 103, 700),
            new TestText("Hello", 72, 700),
            new TestText("Second line", 72, 680),
        ]));

        var document = await CreateExtractor().ExtractAsync(path, CancellationToken);

        var page = document.Pages[0];
        Assert.Equal("Hello World\nSecond line\nTotal: 100.00", page.Text);
        Assert.Equal(["Hello", "World", "Second", "line", "Total:", "100.00"], page.Words.Select(word => word.Text));
    }

    [Fact]
    public async Task ExtractAsync_PageWithoutTextLayer_ReturnsEmptyPage()
    {
        var path = _directory.WriteFile("blank.pdf", TestPdfFactory.BlankPage());

        var document = await CreateExtractor().ExtractAsync(path, CancellationToken);

        var page = Assert.Single(document.Pages);
        Assert.Empty(page.Words);
        Assert.Equal(string.Empty, page.Text);
        Assert.False(document.HasExtractableText);
    }

    [Fact]
    public async Task ExtractAsync_PdfWithZeroPages_ThrowsNoPages()
    {
        var path = _directory.WriteFile("zero.pdf", TestPdfFactory.ZeroPages());

        var exception = await Assert.ThrowsAsync<PdfExtractionException>(
            () => CreateExtractor().ExtractAsync(path, CancellationToken));

        Assert.Equal(PdfExtractionError.NoPages, exception.Error);
    }

    [Fact]
    public async Task ExtractAsync_EmptyFile_ThrowsInvalidPdf()
    {
        var path = _directory.WriteFile("empty.pdf", []);

        var exception = await Assert.ThrowsAsync<PdfExtractionException>(
            () => CreateExtractor().ExtractAsync(path, CancellationToken));

        Assert.Equal(PdfExtractionError.InvalidPdf, exception.Error);
    }

    [Theory]
    [MemberData(nameof(InvalidPdfContents))]
    public async Task ExtractAsync_InvalidOrCorruptedPdf_ThrowsInvalidPdf(string name, byte[] content)
    {
        var path = _directory.WriteFile($"{name}.pdf", content);

        var exception = await Assert.ThrowsAsync<PdfExtractionException>(
            () => CreateExtractor().ExtractAsync(path, CancellationToken));

        Assert.Equal(PdfExtractionError.InvalidPdf, exception.Error);
        Assert.DoesNotContain("pretending", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string, byte[]> InvalidPdfContents() => new()
    {
        { "corrupted", TestPdfFactory.Corrupted() },
        { "plain-text", TestPdfFactory.NotAPdf() },
    };

    [Fact]
    public async Task ExtractAsync_MissingFile_ThrowsFileNotFound()
    {
        var path = Path.Combine(_directory.Path, "does-not-exist.pdf");

        var exception = await Assert.ThrowsAsync<PdfExtractionException>(
            () => CreateExtractor().ExtractAsync(path, CancellationToken));

        Assert.Equal(PdfExtractionError.FileNotFound, exception.Error);
    }

    [Fact]
    public async Task ExtractAsync_CancelledToken_ThrowsOperationCanceled()
    {
        var path = _directory.WriteFile("po.pdf", TestPdfFactory.SamplePurchaseOrder());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateExtractor().ExtractAsync(path, cancellation.Token));
    }

    [Fact]
    public async Task ExtractAsync_MorePagesThanAllowed_ThrowsPageLimitExceeded()
    {
        var pdf = TestPdfFactory.Create([new TestText("1", 72, 700)], [new TestText("2", 72, 700)], [new TestText("3", 72, 700)]);
        var path = _directory.WriteFile("long.pdf", pdf);
        var extractor = CreateExtractor(options => options.MaxPageCount = 2);

        var exception = await Assert.ThrowsAsync<PdfExtractionException>(
            () => extractor.ExtractAsync(path, CancellationToken));

        Assert.Equal(PdfExtractionError.PageLimitExceeded, exception.Error);
    }

    public void Dispose() => _directory.Dispose();

    private static PdfPigTextExtractor CreateExtractor(Action<DocumentProcessingOptions>? configure = null) =>
        TestComponents.CreateExtractor(configure);
}
