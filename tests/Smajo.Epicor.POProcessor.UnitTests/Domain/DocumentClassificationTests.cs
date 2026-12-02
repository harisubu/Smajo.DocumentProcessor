using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.UnitTests.Domain;

public sealed class DocumentClassificationTests
{
    private const PageContentType T = PageContentType.TextBased;
    private const PageContentType I = PageContentType.ImageBased;
    private const PageContentType M = PageContentType.MixedContent;
    private const PageContentType E = PageContentType.Empty;
    private const PageContentType U = PageContentType.Unknown;

    [Fact]
    public void SpecificationExample_DigitalAndScannedPages_IsMixedContent()
    {
        var document = Derive(T, T, I, I, T);

        Assert.Equal(DocumentContentType.MixedContent, document.ContentType);
        Assert.Equal(new PageContentTypeCounts(3, 2, 0, 0, 0), document.PageCounts);
        Assert.Equal([T, T, I, I, T], document.Pages.Select(page => page.ContentType));
    }

    [Theory]
    [InlineData(DocumentContentType.TextBased, new[] { T, T, T })]
    [InlineData(DocumentContentType.ImageBased, new[] { I, I })]
    [InlineData(DocumentContentType.MixedContent, new[] { M })]
    [InlineData(DocumentContentType.MixedContent, new[] { T, M, T })]
    [InlineData(DocumentContentType.Empty, new[] { E, E })]
    [InlineData(DocumentContentType.TextBased, new[] { T, E, T })]
    [InlineData(DocumentContentType.ImageBased, new[] { E, I })]
    [InlineData(DocumentContentType.Unknown, new[] { U })]
    [InlineData(DocumentContentType.Unknown, new[] { U, E })]
    [InlineData(DocumentContentType.TextBased, new[] { T, U, T })]
    [InlineData(DocumentContentType.MixedContent, new[] { T, U, I })]
    public void DocumentType_IsDerivedFromPageTypes(DocumentContentType expected, PageContentType[] pages)
    {
        Assert.Equal(expected, Derive(pages).ContentType);
    }

    [Fact]
    public void UnknownPages_AreCountedEvenWhenTheyDoNotDecideTheDocumentType()
    {
        Assert.Equal(1, Derive(T, U, T).PageCounts.Unknown);
    }

    [Fact]
    public void NoPages_Throws()
    {
        Assert.Throws<DomainException>(() => DocumentClassification.FromPages([]));
    }

    [Fact]
    public void PagesOutOfOrder_Throws()
    {
        Assert.Throws<DomainException>(() => DocumentClassification.FromPages([Page(2, T)]));
    }

    [Fact]
    public void PageBox_WithoutPositiveArea_IsRejected()
    {
        Assert.Throws<DomainException>(() => new PageBox(10, 10, 10, 20));
        Assert.Throws<DomainException>(() => new PageBox(0, 0, 100, double.NaN));
    }

    [Theory]
    [InlineData(-0.1, 0, 0.1, 0.1)]
    [InlineData(0.95, 0, 0.1, 0.1)]
    [InlineData(0, 0, double.NaN, 0.1)]
    public void NormalizedBoundingBox_OutsideUnitSquare_IsRejected(double x, double y, double width, double height)
    {
        Assert.Throws<DomainException>(() => new NormalizedBoundingBox(x, y, width, height, false));
    }

    private static DocumentClassification Derive(params PageContentType[] types) =>
        DocumentClassification.FromPages(types.Select((type, index) => Page(index + 1, type)).ToList());

    private static PageClassification Page(int number, PageContentType type) =>
        new(number, type, PageClassificationRule.NoContent, new PageContentEvidence(0, 0, 0, 0, 0, 0, 0, 0, 0, true, 0));
}
