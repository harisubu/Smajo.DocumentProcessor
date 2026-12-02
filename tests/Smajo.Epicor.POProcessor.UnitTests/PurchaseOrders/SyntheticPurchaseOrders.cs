using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>
/// Synthetic extracted documents and purchase-order results (invented values only, no customer data). Built from
/// domain objects directly; no PDF processing is involved.
/// </summary>
internal static class SyntheticPurchaseOrders
{
    public static readonly ExtractionStrategyId Strategy = new("test.synthetic");
    public static readonly ExtractionStrategyId Resolver = new("test.resolver");
    public static readonly DocumentId DocumentId = new(Guid.Parse("11111111-2222-3333-4444-555555555555"));
    public static readonly DateTimeOffset Started = new(2026, 11, 24, 9, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset Finished = Started.AddSeconds(2);

    /// <summary>
    /// Page 1 (PDF text): "Purchase Order No: PO-2026-00417 Date: 15.03.2026".
    /// Page 2 (OCR): "PO-2026-00417" (0.93), "Total" (0.97), "1,375.00" (0.88), "EUR" (no confidence).
    /// </summary>
    public static ExtractedDocument Document()
    {
        var page1 = Page(1, ExtractionMethod.PdfText, ("Purchase", null), ("Order", null), ("No:", null), ("PO-2026-00417", null), ("Date:", null), ("15.03.2026", null));
        var page2 = Page(2, ExtractionMethod.Ocr, ("PO-2026-00417", 0.93), ("Total", 0.97), ("1,375.00", 0.88), ("EUR", null));
        return new ExtractedDocument([page1, page2], ExtractionMethod.PdfText);
    }

    public static DocumentClassification Classification() => DocumentClassification.FromPages(
    [
        new PageClassification(1, PageContentType.TextBased, PageClassificationRule.TextOnly, Evidence()),
        new PageClassification(2, PageContentType.ImageBased, PageClassificationRule.FullPageImage, Evidence()),
    ]);

    public static FieldCandidate Candidate(FieldPath field, FieldValue value, params FieldEvidence[] evidence) =>
        new(CandidateId.New(), field, value, evidence, Strategy);

    /// <summary>
    /// A finished result: two PO number candidates (page 1 selected, page 2 rejected), an order date, a grand total
    /// from OCR, a line item and an ambiguous supplier name.
    /// </summary>
    public static PurchaseOrderExtractionResult RequiresReviewResult()
    {
        var document = Document();
        var poOnPage1 = new FieldCandidate(
            CandidateId.New(), PurchaseOrderFields.PurchaseOrderNumber, FieldValue.FromText("PO-2026-00417"),
            [FieldEvidence.FromWords(document, 1, [3], Strategy, DocumentId, Started)], Strategy, new ExtractionConfidence(0.9));
        var poOnPage2 = new FieldCandidate(
            CandidateId.New(), PurchaseOrderFields.PurchaseOrderNumber, FieldValue.FromText("PO-2026-00417"),
            [FieldEvidence.FromWords(document, 2, [0], Strategy, DocumentId, Started)], Strategy);
        var date = new FieldCandidate(
            CandidateId.New(), PurchaseOrderFields.OrderDate, FieldValue.FromDate(new DateOnly(2026, 3, 15)),
            [FieldEvidence.FromWords(document, 1, [5], Strategy, DocumentId, Started)], Strategy, new ExtractionConfidence(0.75), rawText: "15.03.2026");
        var total = new FieldCandidate(
            CandidateId.New(), PurchaseOrderFields.GrandTotal, FieldValue.FromMoney(new Money(1375.00m, CurrencyCode.Create("EUR"))),
            [FieldEvidence.FromWords(document, 2, [2, 3], Strategy, DocumentId, Started)], Strategy, rawText: "1,375.00 EUR");
        var quantity = new FieldCandidate(
            CandidateId.New(), FieldPath.LineItem(0, "quantity"), FieldValue.FromDecimal(2.500m),
            [new FieldEvidence(2, "2.500", [], [ExtractionMethod.Ocr], new NormalizedBoundingBox(0.1, 0.5, 0.05, 0.02, false))], Strategy);
        var supplierA = Candidate(PurchaseOrderFields.SupplierName, FieldValue.FromText("Example Components Ltd"), FieldEvidence.FromWords(document, 1, [0, 1], Strategy));
        var supplierB = Candidate(PurchaseOrderFields.SupplierName, FieldValue.FromText("Sample Trading GmbH"), FieldEvidence.FromWords(document, 2, [1], Strategy));

        var resolutions = new List<FieldResolution>
        {
            new(PurchaseOrderFields.PurchaseOrderNumber, FieldResolutionOutcome.Resolved,
                [new CandidateDecision(poOnPage1.Id, CandidateDecisionStatus.Selected), new CandidateDecision(poOnPage2.Id, CandidateDecisionStatus.Rejected, "Footer repetition of the header value.")],
                "Selected the header occurrence.", Resolver),
            new(PurchaseOrderFields.OrderDate, FieldResolutionOutcome.Resolved, [new CandidateDecision(date.Id, CandidateDecisionStatus.Selected)], "Single candidate.", Resolver),
            new(PurchaseOrderFields.GrandTotal, FieldResolutionOutcome.Resolved, [new CandidateDecision(total.Id, CandidateDecisionStatus.Selected)], "Single candidate.", Resolver),
            new(FieldPath.LineItem(0, "quantity"), FieldResolutionOutcome.Resolved, [new CandidateDecision(quantity.Id, CandidateDecisionStatus.Selected)], "Single candidate.", Resolver),
            new(PurchaseOrderFields.SupplierName, FieldResolutionOutcome.Ambiguous,
                [new CandidateDecision(supplierA.Id, CandidateDecisionStatus.Undecided), new CandidateDecision(supplierB.Id, CandidateDecisionStatus.Undecided)],
                "Two different names; needs review.", Resolver),
            new(PurchaseOrderFields.Currency, FieldResolutionOutcome.NoCandidate, [], "No candidate found.", Resolver),
        };

        var validation = new ValidationReport(
        [
            new ValidationIssue("Business.SupplierUnresolved", ValidationCategory.Business, ValidationSeverity.Warning, "The supplier could not be determined.", PurchaseOrderFields.SupplierName),
        ]);

        return PurchaseOrderExtractionResult.NotStarted(new PurchaseOrderExtractionId(Guid.Parse("99999999-8888-7777-6666-555555555555")), DocumentId)
            .Start(Started)
            .Finish(
                PurchaseOrderExtractionStatus.RequiresReview,
                [poOnPage1, poOnPage2, date, total, quantity, supplierA, supplierB],
                resolutions,
                [new ExtractionWarning("Ocr.LowConfidence", "Page 2 contains low-confidence OCR words.", null, 2)],
                validation,
                Finished);
    }

    private static ExtractedPage Page(int number, ExtractionMethod method, params (string Text, double? Confidence)[] words)
    {
        var extracted = words.Select((word, index) =>
        {
            var x = 0.05 + (index * 0.15);
            var normalized = new NormalizedBoundingBox(x, 0.1, 0.12, 0.02, false);
            return new ExtractedWord(word.Text, x * 595, 842 * 0.88, 0.12 * 595, 0.02 * 842, word.Confidence, normalized, true, method);
        }).ToList();

        return new ExtractedPage(number, PageGeometry.Unrotated(595, 842), string.Join(' ', words.Select(word => word.Text)), extracted, PageGraphics.None, method);
    }

    private static PageContentEvidence Evidence() => new(0, 0, 0, 0, 0, 0, 0, 0, 0, true, 0);
}
