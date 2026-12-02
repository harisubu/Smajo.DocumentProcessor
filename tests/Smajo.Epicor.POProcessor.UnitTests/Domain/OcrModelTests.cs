using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.UnitTests.Domain;

public sealed class OcrModelTests
{
    private static readonly RasterImageInfo Raster = new(2479, 3508, 300, RasterPixelFormat.Gray8);

    [Fact]
    public void ExistingWordConstructor_DefaultsToPdfTextWithoutPixelBounds()
    {
        var word = new ExtractedWord("PO", 1, 2, 3, 4);

        Assert.Equal(ExtractionMethod.PdfText, word.ExtractionMethod);
        Assert.Null(word.PixelBounds);
    }

    [Fact]
    public void PixelBounds_AreOnlyAllowedForOcrWords()
    {
        var bounds = new PixelBoundingBox(1, 2, 3, 4);

        Assert.Throws<DomainException>(() => new ExtractedWord("PO", 1, 2, 3, 4, pixelBounds: bounds));
        Assert.Equal(bounds, new ExtractedWord("PO", 1, 2, 3, 4, 0.9, null, true, ExtractionMethod.Ocr, bounds).PixelBounds);
    }

    [Fact]
    public void PixelBoundingBox_RejectsNegativeValues()
    {
        Assert.Throws<DomainException>(() => new PixelBoundingBox(-1, 0, 1, 1));
        Assert.Throws<DomainException>(() => new PixelBoundingBox(0, 0, -1, 1));
    }

    [Fact]
    public void PageWithoutOcrResult_IsNotRequired()
    {
        var page = new ExtractedPage(1, PageGeometry.Unrotated(595, 842), string.Empty, [], PageGraphics.None, ExtractionMethod.PdfText);

        Assert.Equal(PageOcrStatus.NotRequired, page.Ocr.Status);
        Assert.Empty(page.ExtractionMethods);
    }

    [Fact]
    public void CompletedResult_ValidatesCountsAndConfidence()
    {
        var completed = PageOcrResult.Completed(Raster, "eng", 10, 7, 3, 0.91, 1200);

        Assert.Equal(PageOcrStatus.Completed, completed.Status);
        Assert.Null(completed.ErrorCode);
        Assert.Throws<DomainException>(() => PageOcrResult.Completed(Raster, "eng", 5, 4, 3, 0.9, 1));
        Assert.Throws<DomainException>(() => PageOcrResult.Completed(Raster, "eng", 1, 1, 0, 1.5, 1));
        Assert.Throws<DomainException>(() => PageOcrResult.Completed(Raster, "eng", 1, 1, 0, 0.5, -1));
    }

    [Fact]
    public void FailedResult_CarriesTheErrorCode()
    {
        var failed = PageOcrResult.Failed(OcrErrorCode.Timeout, Raster, 60_000);

        Assert.Equal(PageOcrStatus.Failed, failed.Status);
        Assert.Equal(OcrErrorCode.Timeout, failed.ErrorCode);
        Assert.Throws<DomainException>(() => PageOcrResult.Failed((OcrErrorCode)999, null, 0));
    }

    [Fact]
    public void Document_ReportsMethodsAndPartialOcr()
    {
        var geometry = PageGeometry.Unrotated(595, 842);
        var pdfWord = new ExtractedWord("A", 1, 1, 1, 1);
        var ocrWord = new ExtractedWord("B", 1, 1, 1, 1, 0.9, null, true, ExtractionMethod.Ocr);
        var document = new ExtractedDocument(
        [
            new ExtractedPage(1, geometry, "A", [pdfWord], PageGraphics.None, ExtractionMethod.PdfText),
            new ExtractedPage(2, geometry, "B", [ocrWord], PageGraphics.None, ExtractionMethod.Ocr, PageOcrResult.Completed(Raster, "eng", 1, 1, 0, 0.9, 1)),
            new ExtractedPage(3, geometry, string.Empty, [], PageGraphics.None, ExtractionMethod.PdfText, PageOcrResult.Failed(OcrErrorCode.PageTooLarge, null, 1)),
        ], ExtractionMethod.PdfText);

        Assert.Equal([ExtractionMethod.PdfText, ExtractionMethod.Ocr], document.ExtractionMethods);
        Assert.True(document.HasOcrFailures);
        Assert.Equal(ExtractionMethod.PdfText, document.WithPages(document.Pages).ExtractionMethod);

        var scanned = new ExtractedPage(1, geometry, "B", [ocrWord], PageGraphics.None, ExtractionMethod.Ocr, PageOcrResult.Completed(Raster, "eng", 1, 1, 0, 0.9, 1));
        Assert.Equal(ExtractionMethod.Ocr, document.WithPages([scanned]).ExtractionMethod);
    }
}
