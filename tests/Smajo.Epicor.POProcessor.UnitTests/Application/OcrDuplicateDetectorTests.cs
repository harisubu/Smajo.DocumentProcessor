using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Ocr;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.UnitTests.Application;

/// <summary>Conservative duplicate detection between OCR and PDF-text words.</summary>
public sealed class OcrDuplicateDetectorTests
{
    private readonly OcrDuplicateDetector _detector = new(Options.Create(new OcrProcessingOptions()));

    [Fact]
    public void SameWordAtTheSamePosition_IsADuplicate()
    {
        var result = _detector.Filter([Pdf("PO-1234", 0.10, 0.10, 0.20, 0.02)], [Ocr("PO-1234", 0.101, 0.099, 0.198, 0.021)]);

        Assert.Empty(result.Kept);
        Assert.Equal(1, result.DuplicateCount);
    }

    [Theory]
    [InlineData("TOTAL:", "Total")] // case and punctuation
    [InlineData("1,250.00", "1250.00")] // separators
    [InlineData("Northwind", "Northwlnd")] // one OCR character error (similarity 0.89)
    public void SimilarTextAtTheSamePosition_IsADuplicate(string pdfText, string ocrText)
    {
        var result = _detector.Filter([Pdf(pdfText, 0.3, 0.3, 0.1, 0.02)], [Ocr(ocrText, 0.3, 0.3, 0.1, 0.02)]);

        Assert.Equal(1, result.DuplicateCount);
    }

    [Theory]
    [InlineData("1,375.00", "1,875.00")] // one digit differs (letters/digits similarity 0.83)
    [InlineData("PO-4711", "PO-4717")]
    [InlineData("2026-03-15", "2026-03-16")]
    public void DifferentNumbersAtTheSamePosition_AreBothKept(string pdfText, string ocrText)
    {
        // Numbers are compared exactly: if the scan really shows a different value, it must not be dropped.
        var result = _detector.Filter([Pdf(pdfText, 0.3, 0.3, 0.1, 0.02)], [Ocr(ocrText, 0.3, 0.3, 0.1, 0.02)]);

        Assert.Equal(ocrText, Assert.Single(result.Kept).Text);
    }

    [Fact]
    public void RepeatedValuesInDifferentRows_AreBothKept()
    {
        IReadOnlyList<ExtractedWord> pdf = [Pdf("100", 0.5, 0.30, 0.05, 0.015)];
        IReadOnlyList<ExtractedWord> ocr = [Ocr("100", 0.5, 0.40, 0.05, 0.015), Ocr("100", 0.5, 0.45, 0.05, 0.015)];

        var result = _detector.Filter(pdf, ocr);

        Assert.Equal(2, result.Kept.Count);
        Assert.Equal(0, result.DuplicateCount);
    }

    [Fact]
    public void DifferentTextAtTheSamePosition_IsKept()
    {
        // Digital text printed over different scanned content: both are real content.
        var result = _detector.Filter([Pdf("APPROVED", 0.4, 0.4, 0.15, 0.03)], [Ocr("Invoice", 0.4, 0.4, 0.15, 0.03)]);

        Assert.Single(result.Kept);
    }

    [Fact]
    public void SameTextNearbyButNotOverlapping_IsKept()
    {
        var result = _detector.Filter([Pdf("Qty", 0.10, 0.10, 0.05, 0.02)], [Ocr("Qty", 0.10, 0.125, 0.05, 0.02)]);

        Assert.Single(result.Kept);
    }

    [Fact]
    public void OneOcrWordSpanningSeveralPdfWords_IsADuplicate()
    {
        IReadOnlyList<ExtractedWord> pdf = [Pdf("PO:", 0.10, 0.10, 0.04, 0.02), Pdf("4711", 0.145, 0.10, 0.06, 0.02)];

        var result = _detector.Filter(pdf, [Ocr("PO:4711", 0.10, 0.10, 0.105, 0.02)]);

        Assert.Equal(1, result.DuplicateCount);
    }

    [Fact]
    public void OcrFragmentOfAPdfWord_IsADuplicate()
    {
        // OCR split "2026-03-15" into two pieces.
        IReadOnlyList<ExtractedWord> ocr = [Ocr("2026-03", 0.20, 0.20, 0.06, 0.02), Ocr("-15", 0.262, 0.20, 0.03, 0.02)];

        var result = _detector.Filter([Pdf("2026-03-15", 0.20, 0.20, 0.093, 0.02)], ocr);

        Assert.Equal(2, result.DuplicateCount);
    }

    [Fact]
    public void PunctuationOnlyWords_RequireAnExactMatch()
    {
        var result = _detector.Filter([Pdf("-", 0.5, 0.5, 0.01, 0.01)], [Ocr("|", 0.5, 0.5, 0.01, 0.01), Ocr("-", 0.5, 0.5, 0.01, 0.01)]);

        Assert.Equal("|", Assert.Single(result.Kept).Text);
    }

    [Fact]
    public void NoPdfWords_KeepsAllOcrWords()
    {
        var result = _detector.Filter([], [Ocr("A1", 0, 0, 0.1, 0.1), Ocr("B2", 0.2, 0, 0.1, 0.1)]);

        Assert.Equal(2, result.Kept.Count);
    }

    [Theory]
    [InlineData("abc", "abc", 1.0)]
    [InlineData("abcd", "abce", 0.75)]
    [InlineData("", "", 1.0)]
    [InlineData("abc", "", 0.0)]
    public void Similarity_IsOneMinusNormalisedEditDistance(string left, string right, double expected)
    {
        Assert.Equal(expected, OcrDuplicateDetector.Similarity(left, right), 9);
    }

    private static ExtractedWord Pdf(string text, double x, double y, double width, double height) =>
        new(text, x * 595, (1 - y - height) * 842, width * 595, height * 842, normalized: new NormalizedBoundingBox(x, y, width, height, false));

    private static ExtractedWord Ocr(string text, double x, double y, double width, double height) =>
        new(text, x * 595, (1 - y - height) * 842, width * 595, height * 842, 0.9, new NormalizedBoundingBox(x, y, width, height, false), true, ExtractionMethod.Ocr);
}
