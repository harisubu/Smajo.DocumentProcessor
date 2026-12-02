using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.UnitTests.Domain;

public sealed class ExtractedModelTests
{
    private static readonly PageGeometry A4 = PageGeometry.Unrotated(595, 842);

    [Fact]
    public void ExtractedWord_ValidValues_ExposesBoundingBox()
    {
        var word = new ExtractedWord("PO", x: 10, y: 20, width: 30, height: 5);

        Assert.Equal(40, word.Right);
        Assert.Equal(25, word.Top);
        Assert.Null(word.Confidence);
    }

    [Theory]
    [InlineData("", 0, 0, 1, 1, null)]
    [InlineData("x", double.NaN, 0, 1, 1, null)]
    [InlineData("x", 0, double.PositiveInfinity, 1, 1, null)]
    [InlineData("x", 0, 0, -1, 1, null)]
    [InlineData("x", 0, 0, 1, -1, null)]
    [InlineData("x", 0, 0, 1, 1, 1.5)]
    [InlineData("x", 0, 0, 1, 1, -0.1)]
    public void ExtractedWord_InvalidValues_Throws(string text, double x, double y, double width, double height, double? confidence)
    {
        Assert.Throws<DomainException>(() => new ExtractedWord(text, x, y, width, height, confidence));
    }

    [Fact]
    public void ExtractedPage_InvalidPageNumber_Throws()
    {
        Assert.Throws<DomainException>(() => new ExtractedPage(0, A4, string.Empty, [], PageGraphics.None, ExtractionMethod.PdfText));
    }

    [Fact]
    public void ExtractedDocument_NoPages_Throws()
    {
        Assert.Throws<DomainException>(() => new ExtractedDocument([], ExtractionMethod.PdfText));
    }

    [Fact]
    public void ExtractedDocument_PagesOutOfOrder_Throws()
    {
        var page2 = new ExtractedPage(2, A4, string.Empty, [], PageGraphics.None, ExtractionMethod.PdfText);

        Assert.Throws<DomainException>(() => new ExtractedDocument([page2], ExtractionMethod.PdfText));
    }
}
