using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>Field evidence, provenance, candidates and resolutions.</summary>
public sealed class EvidenceAndCandidateTests
{
    private readonly ExtractedDocument _document = SyntheticPurchaseOrders.Document();

    [Fact]
    public void EvidenceFromPdfText_ReferencesWordsAndHasNoOcrConfidence()
    {
        var evidence = FieldEvidence.FromWords(_document, 1, [4, 5], SyntheticPurchaseOrders.Strategy, SyntheticPurchaseOrders.DocumentId, SyntheticPurchaseOrders.Started);

        Assert.Equal(1, evidence.PageNumber);
        Assert.Equal("Date: 15.03.2026", evidence.SourceText);
        Assert.Equal([new WordReference(1, 4), new WordReference(1, 5)], evidence.Words);
        Assert.Equal([ExtractionMethod.PdfText], evidence.ExtractionMethods);
        Assert.Null(evidence.OcrConfidence);
        Assert.Equal(SyntheticPurchaseOrders.Strategy, evidence.StrategyId);
        Assert.Equal(SyntheticPurchaseOrders.DocumentId, evidence.DocumentId);
        Assert.Equal(SyntheticPurchaseOrders.Started, evidence.CreatedAt);
    }

    [Fact]
    public void EvidenceFromOcr_UsesTheLowestWordConfidence()
    {
        var evidence = FieldEvidence.FromWords(_document, 2, [0, 1, 2]);

        Assert.Equal([ExtractionMethod.Ocr], evidence.ExtractionMethods);
        Assert.Equal(0.88, evidence.OcrConfidence);
    }

    [Fact]
    public void EvidenceWithAnOcrWordWithoutConfidence_HasUnknownOcrConfidence()
    {
        // "EUR" was recognised without a confidence value: unknown is not guessed as 0 or 1.
        var evidence = FieldEvidence.FromWords(_document, 2, [2, 3]);

        Assert.Null(evidence.OcrConfidence);
        Assert.Equal("1,375.00 EUR", evidence.SourceText);
    }

    [Fact]
    public void EvidenceBox_IsTheEnvelopeOfTheWordsInNormalisedCoordinates()
    {
        var evidence = FieldEvidence.FromWords(_document, 1, [3, 4]);
        var first = _document.Pages[0].Words[3].Normalized!;
        var last = _document.Pages[0].Words[4].Normalized!;

        Assert.Equal(first.X, evidence.BoundingBox!.X, 9);
        Assert.Equal(last.Right, evidence.BoundingBox.Right, 9);
        Assert.Equal(first.Y, evidence.BoundingBox.Y, 9);
        Assert.Equal(first.Bottom, evidence.BoundingBox.Bottom, 9);
    }

    [Fact]
    public void EvidenceReferences_ResolveToTheSourceWords()
    {
        var evidence = FieldEvidence.FromWords(_document, 2, [2, 3]);

        var words = evidence.ResolveWords(_document);

        Assert.Equal(evidence.SourceText, string.Join(' ', words.Select(word => word.Text)));
        Assert.Same(_document.Pages[1].Words[2], words[0]);
        Assert.All(words, word => Assert.Equal(ExtractionMethod.Ocr, word.ExtractionMethod));
    }

    [Fact]
    public void MixedEvidence_RecordsBothOrigins()
    {
        var evidence = new FieldEvidence(1, "PO-2026-00417", [new WordReference(1, 3)], [ExtractionMethod.Ocr, ExtractionMethod.PdfText], null);

        Assert.Equal([ExtractionMethod.PdfText, ExtractionMethod.Ocr], evidence.ExtractionMethods);
    }

    [Fact]
    public void RegionEvidence_IsAllowedWithoutWords()
    {
        var region = new NormalizedBoundingBox(0.1, 0.2, 0.3, 0.05, false);

        var evidence = new FieldEvidence(2, "2.500", [], [ExtractionMethod.Ocr], region);

        Assert.Empty(evidence.Words);
        Assert.Equal(region, evidence.BoundingBox);
    }

    [Fact]
    public void InvalidEvidence_IsRejected()
    {
        var box = new NormalizedBoundingBox(0, 0, 0.1, 0.1, false);

        Assert.Throws<DomainException>(() => FieldEvidence.FromWords(_document, 1, [99])); // word does not exist
        Assert.Throws<DomainException>(() => FieldEvidence.FromWords(_document, 3, [0])); // page does not exist
        Assert.Throws<DomainException>(() => FieldEvidence.FromWords(_document, 1, []));
        Assert.Throws<DomainException>(() => new FieldEvidence(1, "x", [new WordReference(2, 0)], [ExtractionMethod.Ocr], box)); // other page
        Assert.Throws<DomainException>(() => new FieldEvidence(1, "x", [new WordReference(1, 0), new WordReference(1, 0)], [ExtractionMethod.PdfText], box));
        Assert.Throws<DomainException>(() => new FieldEvidence(1, "x", [], [ExtractionMethod.PdfText], null)); // neither words nor region
        Assert.Throws<DomainException>(() => new FieldEvidence(1, "x", [], [], box)); // no origin
        Assert.Throws<DomainException>(() => new FieldEvidence(1, "x", [], [ExtractionMethod.PdfText], box, ocrConfidence: 0.9)); // OCR confidence without OCR
        Assert.Throws<DomainException>(() => new FieldEvidence(1, "x", [], [ExtractionMethod.Ocr], box, ocrConfidence: 1.2));
        Assert.Throws<DomainException>(() => new FieldEvidence(1, " ", [], [ExtractionMethod.Ocr], box));
    }

    [Fact]
    public void Candidate_CanHaveEvidenceOnSeveralPages()
    {
        var candidate = SyntheticPurchaseOrders.Candidate(
            PurchaseOrderFields.PurchaseOrderNumber,
            FieldValue.FromText("PO-2026-00417"),
            FieldEvidence.FromWords(_document, 1, [3]),
            FieldEvidence.FromWords(_document, 2, [0]));

        Assert.Equal([1, 2], candidate.PageNumbers);
        Assert.Equal(2, candidate.Evidence.Count);
        Assert.Null(candidate.Confidence);
    }

    [Fact]
    public void Candidate_MustMatchTheFieldKind_AndHaveEvidence()
    {
        var evidence = FieldEvidence.FromWords(_document, 1, [5]);

        Assert.Throws<DomainException>(() => SyntheticPurchaseOrders.Candidate(PurchaseOrderFields.OrderDate, FieldValue.FromText("15.03.2026"), evidence));
        Assert.Throws<DomainException>(() => SyntheticPurchaseOrders.Candidate(PurchaseOrderFields.OrderDate, FieldValue.FromDate(new DateOnly(2026, 3, 15))));
    }

    [Fact]
    public void MultipleCandidates_ForOneField_AreResolvedWithExplanations()
    {
        var result = SyntheticPurchaseOrders.RequiresReviewResult();

        var candidates = result.CandidatesFor(PurchaseOrderFields.PurchaseOrderNumber);
        var resolution = result.ResolutionFor(PurchaseOrderFields.PurchaseOrderNumber)!;
        var selected = result.SelectedCandidateFor(PurchaseOrderFields.PurchaseOrderNumber)!;

        Assert.Equal(2, candidates.Count);
        Assert.Equal(FieldResolutionOutcome.Resolved, resolution.Outcome);
        Assert.Equal(1, selected.Evidence[0].PageNumber);
        Assert.Equal("Footer repetition of the header value.", resolution.Decisions.Single(decision => decision.Status == CandidateDecisionStatus.Rejected).Reason);
        Assert.Equal("PO-2026-00417", result.PurchaseOrder!.Header.PurchaseOrderNumber);
        Assert.Null(result.SelectedCandidateFor(PurchaseOrderFields.SupplierName)); // ambiguous: nothing selected
        Assert.Null(result.PurchaseOrder.Header.Supplier);
    }

    [Fact]
    public void ResolutionInvariants_AreEnforced()
    {
        var a = CandidateId.New();
        var b = CandidateId.New();
        var field = PurchaseOrderFields.PurchaseOrderNumber;

        Assert.Throws<DomainException>(() => new CandidateDecision(a, CandidateDecisionStatus.Rejected)); // rejection needs a reason
        Assert.Throws<DomainException>(() => new FieldResolution(field, FieldResolutionOutcome.Resolved, [], "x"));
        Assert.Throws<DomainException>(() => new FieldResolution(field, FieldResolutionOutcome.Resolved,
            [new CandidateDecision(a, CandidateDecisionStatus.Selected), new CandidateDecision(b, CandidateDecisionStatus.Selected)], "x"));
        Assert.Throws<DomainException>(() => new FieldResolution(field, FieldResolutionOutcome.Ambiguous, [new CandidateDecision(a, CandidateDecisionStatus.Undecided)], "x"));
        Assert.Throws<DomainException>(() => new FieldResolution(field, FieldResolutionOutcome.NoCandidate, [new CandidateDecision(a, CandidateDecisionStatus.Undecided)], "x"));
        Assert.Throws<DomainException>(() => new FieldResolution(field, FieldResolutionOutcome.AllRejected, [new CandidateDecision(a, CandidateDecisionStatus.Undecided)], "x"));
        Assert.Throws<DomainException>(() => new FieldResolution(field, FieldResolutionOutcome.Resolved,
            [new CandidateDecision(a, CandidateDecisionStatus.Selected), new CandidateDecision(a, CandidateDecisionStatus.Rejected, "dup")], "x"));
        Assert.Throws<DomainException>(() => new FieldResolution(field, FieldResolutionOutcome.NoCandidate, [], " ")); // explanation required

        var allRejected = new FieldResolution(field, FieldResolutionOutcome.AllRejected, [new CandidateDecision(a, CandidateDecisionStatus.Rejected, "Not a PO number.")], "Rejected all.");
        Assert.Null(allRejected.SelectedCandidateId);
    }

    [Fact]
    public void Assembler_BuildsThePurchaseOrderFromSelectedCandidatesOnly()
    {
        var number = SyntheticPurchaseOrders.Candidate(PurchaseOrderFields.PurchaseOrderNumber, FieldValue.FromText("PO-9"), FieldEvidence.FromWords(_document, 1, [3]));
        var other = SyntheticPurchaseOrders.Candidate(PurchaseOrderFields.PurchaseOrderNumber, FieldValue.FromText("PO-8"), FieldEvidence.FromWords(_document, 2, [0]));
        var resolution = new FieldResolution(PurchaseOrderFields.PurchaseOrderNumber, FieldResolutionOutcome.Resolved,
            [new CandidateDecision(number.Id, CandidateDecisionStatus.Selected), new CandidateDecision(other.Id, CandidateDecisionStatus.Rejected, "Second occurrence.")], "Header value.");

        var purchaseOrder = PurchaseOrderAssembler.Assemble([number, other], [resolution]);

        Assert.Equal("PO-9", purchaseOrder.Header.PurchaseOrderNumber);
        Assert.Throws<DomainException>(() => PurchaseOrderAssembler.Assemble([other], [resolution])); // selected candidate missing
    }
}
