using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>
/// A synthetic <b>scanned</b> header through the real Phase 3 pipeline (PdfPig → classification → PDFium → Tesseract)
/// followed by Phase 5 header extraction. Skipped with a reason when no local language data is configured.
/// </summary>
[Collection(NativeCollection.Name)]
public sealed class HeaderOcrPipelineTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly HeaderTestHarness _harness = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ScannedHeader_IsExtractedFromOcrWords()
    {
        using var engine = TestComponents.CreateOcrEngine();
        var digital = HeaderTestHarness.Pdf(
            (60, 100, "PO Number: PO-2026-00417"),
            (60, 118, "Order Date: 2026-03-15"),
            (330, 400, "Grand Total: 1,390.00 EUR"));
        var raster = await SyntheticRaster.RenderAsync(digital, 1, 300);
        var builder = new RawPdfBuilder();
        builder.AddPage().FullPageScan(raster);
        var path = _directory.WriteFile("scan.pdf", builder.Build());

        var extracted = await TestComponents.CreateExtractor().ExtractAsync(path, CancellationToken);
        var classifier = TestComponents.CreateClassifier();
        var classification = DocumentClassification.FromPages(extracted.Pages.Select(classifier.Classify).ToList());
        var document = await TestComponents.CreateOcrProcessor(TestComponents.CreateRenderer(), engine).ProcessAsync(path, extracted, classification, CancellationToken);

        var (result, context) = await _harness.RunAsync(document);
        var header = result.PurchaseOrder!.Header;

        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
        Assert.Equal("PO-2026-00417", header.PurchaseOrderNumber);
        Assert.Equal(new DateOnly(2026, 3, 15), header.OrderDate);
        Assert.Equal("1390.00", header.GrandTotal!.AmountText);
        Assert.Equal("EUR", header.GrandTotal.Currency!.Value);

        var evidence = result.SelectedCandidateFor(PurchaseOrderFields.PurchaseOrderNumber)!.Evidence[0];
        Assert.Equal([ExtractionMethod.Ocr], evidence.ExtractionMethods);
        Assert.NotNull(evidence.OcrConfidence);
        Assert.Equal(evidence.OcrConfidence, context.GetWord(evidence.Words[0]).Confidence);
    }

    public void Dispose()
    {
        _harness.Dispose();
        _directory.Dispose();
    }
}
