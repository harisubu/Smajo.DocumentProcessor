using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

/// <summary>
/// Classification of synthetic PDFs that reproduce structural characteristics of real purchase orders
/// (digital pages, scans, logos, product images, OCR text layers, outlined text). No real documents are used.
/// </summary>
public sealed class PdfPageClassificationTests : IDisposable
{
    private const double A4Width = TestPdfFactory.A4Width;
    private const double A4Height = TestPdfFactory.A4Height;

    private readonly TemporaryDirectory _directory = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DigitalPage_IsTextBased()
    {
        var result = await ClassifyAsync(TestPdfFactory.SamplePurchaseOrder());

        AssertPage(result.Pages[0], PageContentType.TextBased, PageClassificationRule.TextOnly);
        Assert.Equal(DocumentContentType.TextBased, result.ContentType);
    }

    [Fact]
    public async Task ImageOnlyPage_IsImageBased()
    {
        var result = await ClassifyAsync(Build(page => page.Image(0, 0, A4Width, A4Height, 850, 1100)));

        AssertPage(result.Pages[0], PageContentType.ImageBased, PageClassificationRule.FullPageImage);
        Assert.Equal(1, result.Pages[0].Evidence.ImageCount);
        Assert.Equal(1, result.Pages[0].Evidence.TotalImageCoverageRatio, 6);
    }

    [Fact]
    public async Task DigitalPageWithCompanyLogo_IsTextBased()
    {
        var result = await ClassifyAsync(Build(page => DigitalPurchaseOrder(page).Image(440, 760, 120, 50)));

        AssertPage(result.Pages[0], PageContentType.TextBased, PageClassificationRule.TextWithMinorImages);
        Assert.InRange(result.Pages[0].Evidence.TotalImageCoverageRatio, 0.01, 0.02);
    }

    [Fact]
    public async Task DigitalPageWithSignatureAndLogo_IsTextBased()
    {
        var result = await ClassifyAsync(Build(page => DigitalPurchaseOrder(page).Image(440, 760, 120, 50).Image(72, 80, 150, 40)));

        AssertPage(result.Pages[0], PageContentType.TextBased, PageClassificationRule.TextWithMinorImages);
        Assert.Equal(2, result.Pages[0].Evidence.ImageCount);
    }

    [Fact]
    public async Task TextWithSeveralProductImages_IsMixedContent()
    {
        var result = await ClassifyAsync(Build(page => DigitalPurchaseOrder(page)
            .Image(72, 300, 200, 150)
            .Image(320, 300, 200, 150)));

        AssertPage(result.Pages[0], PageContentType.MixedContent, PageClassificationRule.TextWithSignificantImages);
        Assert.Equal(DocumentContentType.MixedContent, result.ContentType);
    }

    [Fact]
    public async Task EmptyPage_IsEmpty()
    {
        var result = await ClassifyAsync(TestPdfFactory.BlankPage());

        AssertPage(result.Pages[0], PageContentType.Empty, PageClassificationRule.NoContent);
        Assert.Equal(DocumentContentType.Empty, result.ContentType);
    }

    [Fact]
    public async Task ScannedPageWithInvisibleOcrLayer_IsImageBased()
    {
        var builder = new RawPdfBuilder();
        builder.AddPage()
            .Image(0, 0, A4Width, A4Height)
            .InvisibleText("Purchase order number TEST-0001", 72, 760)
            .InvisibleText("Delivery address Example Street 1", 72, 740);
        var pdf = builder.Build();

        var (result, document) = await ClassifyWithDocumentAsync(pdf);

        AssertPage(result.Pages[0], PageContentType.ImageBased, PageClassificationRule.FullPageImageWithInvisibleText);
        Assert.True(document.HasExtractableText);
        Assert.All(document.Pages[0].Words, word => Assert.False(word.IsVisible));
        Assert.Equal(0, result.Pages[0].Evidence.VisibleWordCount);
    }

    [Fact]
    public async Task ScanStoredAsHorizontalStrips_IsImageBased()
    {
        var result = await ClassifyAsync(Build(page => page
            .Image(0, 0, A4Width, A4Height / 4)
            .Image(0, A4Height / 4, A4Width, A4Height / 4)
            .Image(0, A4Height / 2, A4Width, A4Height / 4)
            .Image(0, A4Height * 3 / 4, A4Width, A4Height / 4)));

        AssertPage(result.Pages[0], PageContentType.ImageBased, PageClassificationRule.FullPageImage);
        Assert.Equal(4, result.Pages[0].Evidence.ImageCount);
    }

    [Fact]
    public async Task FullPageInlineImage_IsDetected()
    {
        var (result, document) = await ClassifyWithDocumentAsync(Build(page => page.InlineImage(0, 0, A4Width, A4Height)));

        AssertPage(result.Pages[0], PageContentType.ImageBased, PageClassificationRule.FullPageImage);
        Assert.True(Assert.Single(document.Pages[0].Graphics.Images).IsInline);
    }

    [Fact]
    public async Task OutlinedTextOrDrawingOnly_IsUnknown()
    {
        var result = await ClassifyAsync(Build(page => page.Rectangle(50, 50, 400, 300).Rectangle(60, 60, 100, 20)));

        AssertPage(result.Pages[0], PageContentType.Unknown, PageClassificationRule.VectorGraphicsOnly);
        Assert.Equal(DocumentContentType.Unknown, result.ContentType);
    }

    [Fact]
    public async Task PageWithOnlyAPageNumber_IsUnknown()
    {
        var result = await ClassifyAsync(Build(page => page.Text("Page 3", 280, 40)));

        AssertPage(result.Pages[0], PageContentType.Unknown, PageClassificationRule.InsufficientText);
    }

    [Fact]
    public async Task FiveDigitalAndScannedPages_MatchTheSpecificationExample()
    {
        var builder = new RawPdfBuilder();
        DigitalPurchaseOrder(builder.AddPage()); // 1 digital header
        DigitalPurchaseOrder(builder.AddPage()); // 2 digital line items
        builder.AddPage().Image(0, 0, A4Width, A4Height); // 3 scanned supporting document
        builder.AddPage().Image(0, 0, A4Width, A4Height); // 4 scanned signature page
        DigitalPurchaseOrder(builder.AddPage()); // 5 digital terms and conditions

        var result = await ClassifyAsync(builder.Build());

        Assert.Equal(
            [PageContentType.TextBased, PageContentType.TextBased, PageContentType.ImageBased, PageContentType.ImageBased, PageContentType.TextBased],
            result.Pages.Select(page => page.ContentType));
        Assert.Equal(DocumentContentType.MixedContent, result.ContentType);
        Assert.Equal(new PageContentTypeCounts(3, 2, 0, 0, 0), result.PageCounts);
    }

    [Fact]
    public async Task FakeBoldTextDrawnWithFillThenStroke_IsVisibleText()
    {
        // Seen in real sample POs: about 40 % of letters drawn with render mode 2 to simulate bold.
        // The page contains ONLY mode-2 text, so it can be TextBased only if that text is treated as visible.
        var builder = new RawPdfBuilder();
        builder.AddPage(612, 792).FillThenStrokeText("PURCHASE ORDER TOTAL AMOUNT", 72, 700);
        var pdf = builder.Build();

        // Guard: the fixture really produces render mode 2 (otherwise this test would prove nothing).
        using (var raw = UglyToad.PdfPig.PdfDocument.Open(pdf))
        {
            var letters = raw.GetPage(1).Letters;
            Assert.NotEmpty(letters);
            Assert.All(letters, letter => Assert.Equal(UglyToad.PdfPig.Core.TextRenderingMode.FillThenStroke, letter.RenderingMode));
        }

        var (result, document) = await ClassifyWithDocumentAsync(pdf);

        AssertPage(result.Pages[0], PageContentType.TextBased, PageClassificationRule.TextOnly);
        Assert.All(document.Pages[0].Words, word => Assert.True(word.IsVisible));
        Assert.Equal(4, result.Pages[0].Evidence.VisibleWordCount);
        Assert.Equal(0, result.Pages[0].Evidence.InvisibleWordCount);
    }

    [Theory]
    [InlineData(0)] // Fill
    [InlineData(1)] // Stroke
    [InlineData(2)] // FillThenStroke
    [InlineData(4)] // FillClip
    [InlineData(5)] // StrokeClip
    [InlineData(6)] // FillThenStrokeClip
    public async Task PaintingTextRenderModes_AreVisible(int mode)
    {
        var (result, _) = await ClassifyWithDocumentAsync(Build(page => page.TextWithRenderMode("Visible words on this page", 72, 700, mode)));

        Assert.Equal(5, result.Pages[0].Evidence.VisibleWordCount);
        Assert.Equal(0, result.Pages[0].Evidence.InvisibleWordCount);
    }

    [Theory]
    [InlineData(3)] // Neither
    [InlineData(7)] // NeitherClip
    public async Task NonPaintingTextRenderModes_AreInvisible(int mode)
    {
        var (result, _) = await ClassifyWithDocumentAsync(Build(page => page.TextWithRenderMode("Hidden words on this page", 72, 700, mode)));

        Assert.Equal(0, result.Pages[0].Evidence.VisibleWordCount);
        Assert.Equal(5, result.Pages[0].Evidence.InvisibleWordCount);
    }

    [Fact]
    public async Task ScanDrawnThroughFormXObject_IsImageBased()
    {
        var result = await ClassifyAsync(Build(page => page.InFormXObject().Image(0, 0, A4Width, A4Height)));

        AssertPage(result.Pages[0], PageContentType.ImageBased, PageClassificationRule.FullPageImage);
    }

    [Fact]
    public async Task DigitalPageWithLogo_DrawnThroughFormXObject_IsTextBased()
    {
        var result = await ClassifyAsync(Build(page => DigitalPurchaseOrder(page.InFormXObject()).Image(440, 760, 120, 50)));

        AssertPage(result.Pages[0], PageContentType.TextBased, PageClassificationRule.TextWithMinorImages);
        Assert.Equal(1, result.Pages[0].Evidence.ImageCount);
    }

    [Fact]
    public async Task OcrLayerDrawnThroughFormXObject_IsImageBased()
    {
        var result = await ClassifyAsync(Build(page => page.InFormXObject()
            .Image(0, 0, A4Width, A4Height)
            .InvisibleText("Purchase order number TEST-0001", 72, 760)));

        AssertPage(result.Pages[0], PageContentType.ImageBased, PageClassificationRule.FullPageImageWithInvisibleText);
    }

    [Fact]
    public async Task DigitalPageWithLargeSignatureAndLogo_IsMixedNotImageBased()
    {
        // Logo (120×50) + large signature image (300×150) ≈ 10.2 % of A4: significant, but text keeps it out of ImageBased.
        var result = await ClassifyAsync(Build(page => DigitalPurchaseOrder(page).Image(440, 760, 120, 50).Image(72, 60, 300, 150)));

        Assert.InRange(result.Pages[0].Evidence.TotalImageCoverageRatio, 0.10, 0.11);
        AssertPage(result.Pages[0], PageContentType.MixedContent, PageClassificationRule.TextWithSignificantImages);
    }

    [Fact]
    public async Task ScannedPageInLandscapeRotation_IsStillImageBased()
    {
        var result = await ClassifyAsync(Build(page => page.WithRotation(90).Image(0, 0, A4Width, A4Height)));

        AssertPage(result.Pages[0], PageContentType.ImageBased, PageClassificationRule.FullPageImage);
    }

    public void Dispose() => _directory.Dispose();

    private static RawPdfPage DigitalPurchaseOrder(RawPdfPage page) => page
        .Text("PURCHASE ORDER", 72, 780, 16)
        .Text("PO Number: TEST-0001   Date: 2026-01-15", 72, 740)
        .Text("Supplier: Example Components Ltd", 72, 720)
        .Text("Item  Description        Qty  Unit  Price", 72, 680)
        .Text("1     Synthetic widget   10   EA    12.50", 72, 660);

    private static byte[] Build(Action<RawPdfPage> draw)
    {
        var builder = new RawPdfBuilder();
        draw(builder.AddPage());
        return builder.Build();
    }

    private async Task<DocumentClassification> ClassifyAsync(byte[] pdf) => (await ClassifyWithDocumentAsync(pdf)).Classification;

    private async Task<(DocumentClassification Classification, ExtractedDocument Document)> ClassifyWithDocumentAsync(byte[] pdf)
    {
        var path = _directory.WriteFile($"{Guid.NewGuid():N}.pdf", pdf);
        var document = await TestComponents.CreateExtractor().ExtractAsync(path, CancellationToken);
        var classifier = TestComponents.CreateClassifier();
        return (DocumentClassification.FromPages(document.Pages.Select(classifier.Classify).ToList()), document);
    }

    private static void AssertPage(PageClassification page, PageContentType contentType, PageClassificationRule rule)
    {
        Assert.Equal(contentType, page.ContentType);
        Assert.Equal(rule, page.Rule);
    }
}
