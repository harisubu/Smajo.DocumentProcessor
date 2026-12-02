using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>Confidence separation and the extraction lifecycle.</summary>
public sealed class ConfidenceAndLifecycleTests
{
    private static readonly PurchaseOrderExtractionId Id = new(Guid.Parse("99999999-8888-7777-6666-555555555555"));
    private static readonly DateTimeOffset Started = SyntheticPurchaseOrders.Started;
    private static readonly DateTimeOffset Finished = SyntheticPurchaseOrders.Finished;

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.42)]
    [InlineData(1.0)]
    public void ExtractionConfidence_AcceptsTheUnitRange(double value)
    {
        Assert.Equal(value, new ExtractionConfidence(value).Value);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ExtractionConfidence_RejectsOtherValues(double value)
    {
        Assert.Throws<DomainException>(() => new ExtractionConfidence(value));
    }

    [Fact]
    public void OcrAndExtractionConfidence_AreSeparateValues()
    {
        var result = SyntheticPurchaseOrders.RequiresReviewResult();
        var selected = result.SelectedCandidateFor(PurchaseOrderFields.PurchaseOrderNumber)!;
        var total = result.SelectedCandidateFor(PurchaseOrderFields.GrandTotal)!;
        var ocrNumber = result.CandidatesFor(PurchaseOrderFields.PurchaseOrderNumber).Single(candidate => candidate.Id != selected.Id);

        // PDF-text evidence: no OCR confidence, but the strategy reported its own confidence.
        Assert.Null(selected.Evidence[0].OcrConfidence);
        Assert.Equal(0.9, selected.Confidence!.Value);

        // OCR evidence: OCR confidence present, extraction confidence not provided (null, not zero).
        Assert.Equal(0.93, ocrNumber.Evidence[0].OcrConfidence);
        Assert.Null(ocrNumber.Confidence);

        // OCR evidence including a word without confidence: unknown.
        Assert.Null(total.Evidence[0].OcrConfidence);
        Assert.Null(total.Confidence);

        // Distinct types make it impossible to assign one kind of confidence to the other.
        Assert.Equal(typeof(double?), typeof(FieldEvidence).GetProperty(nameof(FieldEvidence.OcrConfidence))!.PropertyType);
        Assert.Equal(typeof(ExtractionConfidence), typeof(FieldCandidate).GetProperty(nameof(FieldCandidate.Confidence))!.PropertyType);
    }

    [Fact]
    public void BusinessValidation_DoesNotChangeConfidencesOrValues()
    {
        var withoutValidation = SyntheticPurchaseOrders.RequiresReviewResult();
        var failedValidation = new ValidationReport(
        [
            new ValidationIssue("Business.TotalMismatch", ValidationCategory.Business, ValidationSeverity.Error, "Totals do not reconcile.", PurchaseOrderFields.GrandTotal),
        ]);

        var validated = PurchaseOrderExtractionResult.NotStarted(Id).Start(Started).Finish(
            PurchaseOrderExtractionStatus.RequiresReview,
            withoutValidation.Candidates,
            withoutValidation.Resolutions,
            [],
            failedValidation,
            Finished);

        Assert.Equal(ValidationOutcome.Failed, validated.Validation!.Outcome);
        Assert.Equal(
            withoutValidation.Candidates.Select(candidate => (candidate.Confidence, candidate.Evidence[0].OcrConfidence, candidate.Value)),
            validated.Candidates.Select(candidate => (candidate.Confidence, candidate.Evidence[0].OcrConfidence, candidate.Value)));
        Assert.Equal(withoutValidation.PurchaseOrder!.Header.GrandTotal, validated.PurchaseOrder!.Header.GrandTotal);
    }

    [Fact]
    public void ValidationReport_SeparatesStructuralAndBusinessIssues()
    {
        var report = new ValidationReport(
        [
            new ValidationIssue("Structural.AmountUnparseable", ValidationCategory.Structural, ValidationSeverity.Error, "Not a decimal.", PurchaseOrderFields.Subtotal),
            new ValidationIssue("Business.SupplierMissing", ValidationCategory.Business, ValidationSeverity.Warning, "No supplier."),
        ]);

        Assert.Single(report.For(ValidationCategory.Structural));
        Assert.Single(report.For(ValidationCategory.Business));
        Assert.Equal(ValidationOutcome.Failed, report.Outcome);
        Assert.Equal(ValidationOutcome.Passed, ValidationReport.Empty.Outcome);
        Assert.Equal(ValidationOutcome.PassedWithWarnings, new ValidationReport([report.Issues[1]]).Outcome);
        Assert.Throws<DomainException>(() => new ValidationIssue("not valid!", ValidationCategory.Business, ValidationSeverity.Error, "x"));
    }

    [Theory]
    [InlineData(PurchaseOrderExtractionStatus.Completed)]
    [InlineData(PurchaseOrderExtractionStatus.PartiallyCompleted)]
    [InlineData(PurchaseOrderExtractionStatus.RequiresReview)]
    public void Lifecycle_NotStartedInProgressFinished(PurchaseOrderExtractionStatus outcome)
    {
        var notStarted = PurchaseOrderExtractionResult.NotStarted(Id, SyntheticPurchaseOrders.DocumentId);
        var inProgress = notStarted.Start(Started);
        var finished = inProgress.Finish(outcome, [], [], [], null, Finished);

        Assert.Equal(PurchaseOrderExtractionStatus.NotStarted, notStarted.Status);
        Assert.Null(notStarted.StartedAt);
        Assert.Equal(PurchaseOrderExtractionStatus.InProgress, inProgress.Status);
        Assert.Null(inProgress.PurchaseOrder);
        Assert.Equal(outcome, finished.Status);
        Assert.NotNull(finished.PurchaseOrder); // possibly empty, but present
        Assert.Equal(Finished, finished.FinishedAt);
        Assert.Equal(SyntheticPurchaseOrders.DocumentId, finished.DocumentId);
    }

    [Fact]
    public void Lifecycle_Failed_FromNotStartedOrInProgress()
    {
        var failure = new ExtractionFailure("Extraction.DocumentUnreadable", "The document has no readable pages.");

        var early = PurchaseOrderExtractionResult.NotStarted(Id).Fail(failure, Finished);
        var late = PurchaseOrderExtractionResult.NotStarted(Id).Start(Started).Fail(failure, Finished, warnings: [new ExtractionWarning("Ocr.PageFailed", "OCR failed on page 2.", pageNumber: 2)]);

        Assert.Equal(PurchaseOrderExtractionStatus.Failed, early.Status);
        Assert.Equal(failure, late.Failure);
        Assert.Null(late.PurchaseOrder);
        Assert.Single(late.Warnings);
    }

    [Fact]
    public void Lifecycle_ReviewCanBeApproved_AndPartialResultsCanBeReRun()
    {
        var review = SyntheticPurchaseOrders.RequiresReviewResult();
        var approved = review.Approve(Finished.AddMinutes(5));
        var partial = PurchaseOrderExtractionResult.NotStarted(Id).Start(Started).Finish(PurchaseOrderExtractionStatus.PartiallyCompleted, [], [], [], null, Finished);
        var rerun = partial.Start(Finished.AddMinutes(1));

        Assert.Equal(PurchaseOrderExtractionStatus.Completed, approved.Status);
        Assert.Equal(review.PurchaseOrder, approved.PurchaseOrder);
        Assert.Equal(PurchaseOrderExtractionStatus.InProgress, rerun.Status);
        Assert.Empty(rerun.Candidates); // a re-run starts from scratch
    }

    [Fact]
    public void Lifecycle_InvalidTransitionsAreRejected()
    {
        var notStarted = PurchaseOrderExtractionResult.NotStarted(Id);
        var completed = notStarted.Start(Started).Finish(PurchaseOrderExtractionStatus.Completed, [], [], [], null, Finished);
        var failed = notStarted.Fail(new ExtractionFailure("X", "Y"), Finished);

        Assert.Throws<DomainException>(() => notStarted.Finish(PurchaseOrderExtractionStatus.Completed, [], [], [], null, Finished));
        Assert.Throws<DomainException>(() => notStarted.Start(Started).Finish(PurchaseOrderExtractionStatus.Failed, [], [], [], null, Finished));
        Assert.Throws<DomainException>(() => completed.Start(Finished));
        Assert.Throws<DomainException>(() => completed.Fail(new ExtractionFailure("X", "Y"), Finished));
        Assert.Throws<DomainException>(() => failed.Start(Finished));
        Assert.Throws<DomainException>(() => completed.Approve(Finished));
        Assert.Throws<DomainException>(() => notStarted.Start(Started).Finish(PurchaseOrderExtractionStatus.Completed, [], [], [], null, Started.AddSeconds(-1)));
    }

    [Theory]
    [InlineData(PurchaseOrderExtractionStatus.NotStarted, PurchaseOrderExtractionStatus.InProgress, true)]
    [InlineData(PurchaseOrderExtractionStatus.NotStarted, PurchaseOrderExtractionStatus.Failed, true)]
    [InlineData(PurchaseOrderExtractionStatus.NotStarted, PurchaseOrderExtractionStatus.Completed, false)]
    [InlineData(PurchaseOrderExtractionStatus.InProgress, PurchaseOrderExtractionStatus.Completed, true)]
    [InlineData(PurchaseOrderExtractionStatus.InProgress, PurchaseOrderExtractionStatus.PartiallyCompleted, true)]
    [InlineData(PurchaseOrderExtractionStatus.InProgress, PurchaseOrderExtractionStatus.RequiresReview, true)]
    [InlineData(PurchaseOrderExtractionStatus.InProgress, PurchaseOrderExtractionStatus.Failed, true)]
    [InlineData(PurchaseOrderExtractionStatus.InProgress, PurchaseOrderExtractionStatus.NotStarted, false)]
    [InlineData(PurchaseOrderExtractionStatus.PartiallyCompleted, PurchaseOrderExtractionStatus.InProgress, true)]
    [InlineData(PurchaseOrderExtractionStatus.PartiallyCompleted, PurchaseOrderExtractionStatus.RequiresReview, true)]
    [InlineData(PurchaseOrderExtractionStatus.PartiallyCompleted, PurchaseOrderExtractionStatus.Completed, false)]
    [InlineData(PurchaseOrderExtractionStatus.RequiresReview, PurchaseOrderExtractionStatus.Completed, true)]
    [InlineData(PurchaseOrderExtractionStatus.RequiresReview, PurchaseOrderExtractionStatus.InProgress, true)]
    [InlineData(PurchaseOrderExtractionStatus.RequiresReview, PurchaseOrderExtractionStatus.Failed, false)]
    [InlineData(PurchaseOrderExtractionStatus.Completed, PurchaseOrderExtractionStatus.InProgress, false)]
    [InlineData(PurchaseOrderExtractionStatus.Failed, PurchaseOrderExtractionStatus.InProgress, false)]
    public void Lifecycle_TransitionTable(PurchaseOrderExtractionStatus from, PurchaseOrderExtractionStatus to, bool allowed)
    {
        Assert.Equal(allowed, PurchaseOrderExtractionLifecycle.CanTransition(from, to));
    }

    [Fact]
    public void Result_RejectsInconsistentData()
    {
        var valid = SyntheticPurchaseOrders.RequiresReviewResult();

        PurchaseOrderExtractionResult Restore(PurchaseOrder? purchaseOrder = null, IReadOnlyList<FieldCandidate>? candidates = null, IReadOnlyList<FieldResolution>? resolutions = null,
            PurchaseOrderExtractionStatus status = PurchaseOrderExtractionStatus.RequiresReview, DateTimeOffset? finished = null) =>
            PurchaseOrderExtractionResult.Restore(valid.Id, valid.DocumentId, status, purchaseOrder ?? valid.PurchaseOrder, candidates ?? valid.Candidates,
                resolutions ?? valid.Resolutions, valid.Warnings, valid.Validation, null, valid.StartedAt, finished ?? valid.FinishedAt);

        // A resolution decides a candidate that is not part of the result.
        Assert.Throws<DomainException>(() => Restore(candidates: valid.Candidates.Skip(1).ToList()));

        // The purchase order value differs from the selected candidate.
        var tampered = new PurchaseOrder(valid.PurchaseOrder!.Header with { PurchaseOrderNumber = "PO-OTHER" }, valid.PurchaseOrder.LineItems);
        Assert.Throws<DomainException>(() => Restore(purchaseOrder: tampered));

        // Duplicate candidate ids, duplicate field resolutions.
        Assert.Throws<DomainException>(() => Restore(candidates: [.. valid.Candidates, valid.Candidates[0]]));
        Assert.Throws<DomainException>(() => Restore(resolutions: [.. valid.Resolutions, valid.Resolutions[0]]));

        // Data in an unfinished state.
        Assert.Throws<DomainException>(() => PurchaseOrderExtractionResult.Restore(valid.Id, null, PurchaseOrderExtractionStatus.InProgress, valid.PurchaseOrder, [], [], [], null, null, Started, null));

        // A finished state without data or finish time.
        Assert.Throws<DomainException>(() => PurchaseOrderExtractionResult.Restore(valid.Id, null, PurchaseOrderExtractionStatus.Completed, null, [], [], [], null, null, Started, Finished));
        Assert.Throws<DomainException>(() => PurchaseOrderExtractionResult.Restore(valid.Id, null, PurchaseOrderExtractionStatus.Completed, PurchaseOrder.Empty, [], [], [], null, null, Started, null));

        // A failed state without failure details.
        Assert.Throws<DomainException>(() => PurchaseOrderExtractionResult.Restore(valid.Id, null, PurchaseOrderExtractionStatus.Failed, null, [], [], [], null, null, Started, Finished));
    }
}
