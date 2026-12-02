using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders;

/// <summary>
/// Everything a field extraction strategy may read: the unified extracted document (pages, words with original and
/// normalised coordinates, word origin and OCR confidence, OCR page outcome) and the Phase 2 page classification.
/// </summary>
/// <remarks>
/// Strategies work on the unified word model and do not need to know whether a word came from the PDF text layer or
/// OCR; that information is available on each word when it matters. The context is read-only and creates evidence
/// that references words instead of copying content.
/// </remarks>
public sealed class PurchaseOrderExtractionContext
{
    private readonly TimeProvider _timeProvider;

    public PurchaseOrderExtractionContext(
        ExtractedDocument document,
        DocumentClassification classification,
        DocumentId? documentId = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(classification);

        if (classification.Pages.Count != document.PageCount
            || classification.Pages.Select(page => page.PageNumber).Order().Where((number, index) => number != index + 1).Any())
        {
            throw new DomainException("The classification must cover exactly the pages of the document.");
        }

        Document = document;
        Classification = classification;
        DocumentId = documentId;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The unified extraction result (PDF text and OCR words).</summary>
    public ExtractedDocument Document { get; }

    /// <summary>Per-page and document content classification.</summary>
    public DocumentClassification Classification { get; }

    /// <summary>The source document identifier, when the caller has one.</summary>
    public DocumentId? DocumentId { get; }

    public IReadOnlyList<ExtractedPage> Pages => Document.Pages;

    /// <summary>Builds a context from the result of the existing text extraction use case.</summary>
    public static PurchaseOrderExtractionContext FromExtraction(DocumentTextExtractionResult result, DocumentId? documentId = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new PurchaseOrderExtractionContext(result.Document, result.Classification, documentId, timeProvider);
    }

    public ExtractedPage GetPage(int pageNumber) =>
        pageNumber >= 1 && pageNumber <= Document.PageCount
            ? Document.Pages[pageNumber - 1]
            : throw new ArgumentOutOfRangeException(nameof(pageNumber), "The page does not exist in the document.");

    public PageClassification GetPageClassification(int pageNumber) =>
        Classification.Pages.FirstOrDefault(page => page.PageNumber == pageNumber)
        ?? throw new ArgumentOutOfRangeException(nameof(pageNumber), "The page does not exist in the document.");

    /// <summary>Resolves a word reference created from this document.</summary>
    public ExtractedWord GetWord(WordReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return reference.Resolve(Document);
    }

    /// <summary>Every word of the document with its reference, in page and reading order.</summary>
    public IEnumerable<(WordReference Reference, ExtractedWord Word)> EnumerateWords() =>
        Document.Pages.SelectMany(page => page.Words.Select((word, index) => (new WordReference(page.PageNumber, index), word)));

    /// <summary>
    /// Creates evidence from words of one page (text, origin, envelope, OCR confidence), stamped with the strategy,
    /// the document id and the current time.
    /// </summary>
    public FieldEvidence CreateEvidence(int pageNumber, IReadOnlyList<int> wordIndexes, ExtractionStrategyId strategyId)
    {
        ArgumentNullException.ThrowIfNull(strategyId);
        return FieldEvidence.FromWords(Document, pageNumber, wordIndexes, strategyId, DocumentId, _timeProvider.GetUtcNow());
    }
}
