using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>The extraction context exposes the unified extracted document to future strategies.</summary>
public sealed class PurchaseOrderExtractionContextTests
{
    [Fact]
    public void Context_ExposesPagesWordsClassificationAndOrigins()
    {
        var context = PurchaseOrderExtractionContext.FromExtraction(
            new DocumentTextExtractionResult("synthetic.pdf", SyntheticPurchaseOrders.Document(), SyntheticPurchaseOrders.Classification()),
            SyntheticPurchaseOrders.DocumentId);

        Assert.Equal(2, context.Pages.Count);
        Assert.Equal(PageContentType.ImageBased, context.GetPageClassification(2).ContentType);
        Assert.Equal(10, context.EnumerateWords().Count());

        var (reference, word) = context.EnumerateWords().Single(item => item.Word.Text == "1,375.00");
        Assert.Equal(new WordReference(2, 2), reference);
        Assert.Same(word, context.GetWord(reference));
        Assert.Equal(ExtractionMethod.Ocr, word.ExtractionMethod);
        Assert.Equal(0.88, word.Confidence);
        Assert.NotNull(word.Normalized);
    }

    [Fact]
    public void CreateEvidence_IsStampedWithStrategyDocumentAndTime()
    {
        var clock = new FixedTimeProvider(SyntheticPurchaseOrders.Started);
        var context = new PurchaseOrderExtractionContext(SyntheticPurchaseOrders.Document(), SyntheticPurchaseOrders.Classification(), SyntheticPurchaseOrders.DocumentId, clock);

        var evidence = context.CreateEvidence(1, [3], SyntheticPurchaseOrders.Strategy);

        Assert.Equal("PO-2026-00417", evidence.SourceText);
        Assert.Equal(SyntheticPurchaseOrders.Strategy, evidence.StrategyId);
        Assert.Equal(SyntheticPurchaseOrders.DocumentId, evidence.DocumentId);
        Assert.Equal(SyntheticPurchaseOrders.Started, evidence.CreatedAt);
    }

    [Fact]
    public void Context_RejectsAClassificationOfAnotherDocument()
    {
        var onePage = DocumentClassification.FromPages([SyntheticPurchaseOrders.Classification().Pages[0]]);

        Assert.Throws<DomainException>(() => new PurchaseOrderExtractionContext(SyntheticPurchaseOrders.Document(), onePage));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PurchaseOrderExtractionContext(SyntheticPurchaseOrders.Document(), SyntheticPurchaseOrders.Classification()).GetPage(3));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
