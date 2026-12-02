using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

/// <summary>Lifecycle state of a purchase-order extraction.</summary>
public enum PurchaseOrderExtractionStatus
{
    NotStarted = 1,
    InProgress = 2,

    /// <summary>Finished; the result is considered complete by the extractor.</summary>
    Completed = 3,

    /// <summary>Finished, but some fields could not be determined.</summary>
    PartiallyCompleted = 4,

    /// <summary>Finished with an error; see <see cref="PurchaseOrderExtractionResult.Failure"/>.</summary>
    Failed = 5,

    /// <summary>Finished; a person has to review ambiguous or questionable values.</summary>
    RequiresReview = 6,
}

/// <summary>
/// Allowed status transitions. Completed and Failed are final; partial and review results can be re-run
/// (back to InProgress); a reviewed result can be approved (RequiresReview → Completed).
/// </summary>
public static class PurchaseOrderExtractionLifecycle
{
    private static readonly Dictionary<PurchaseOrderExtractionStatus, PurchaseOrderExtractionStatus[]> Allowed = new()
    {
        [PurchaseOrderExtractionStatus.NotStarted] = [PurchaseOrderExtractionStatus.InProgress, PurchaseOrderExtractionStatus.Failed],
        [PurchaseOrderExtractionStatus.InProgress] =
        [
            PurchaseOrderExtractionStatus.Completed,
            PurchaseOrderExtractionStatus.PartiallyCompleted,
            PurchaseOrderExtractionStatus.RequiresReview,
            PurchaseOrderExtractionStatus.Failed,
        ],
        [PurchaseOrderExtractionStatus.PartiallyCompleted] = [PurchaseOrderExtractionStatus.InProgress, PurchaseOrderExtractionStatus.RequiresReview],
        [PurchaseOrderExtractionStatus.RequiresReview] = [PurchaseOrderExtractionStatus.InProgress, PurchaseOrderExtractionStatus.Completed],
        [PurchaseOrderExtractionStatus.Completed] = [],
        [PurchaseOrderExtractionStatus.Failed] = [],
    };

    public static bool CanTransition(PurchaseOrderExtractionStatus from, PurchaseOrderExtractionStatus to) =>
        Allowed.TryGetValue(from, out var targets) && targets.Contains(to);

    public static bool IsFinished(PurchaseOrderExtractionStatus status) => status is
        PurchaseOrderExtractionStatus.Completed or PurchaseOrderExtractionStatus.PartiallyCompleted
        or PurchaseOrderExtractionStatus.RequiresReview or PurchaseOrderExtractionStatus.Failed;
}

/// <summary>A non-fatal observation made during extraction (for example "page 3 could not be read by OCR").</summary>
public sealed record ExtractionWarning
{
    public ExtractionWarning(string code, string message, FieldPath? field = null, int? pageNumber = null)
    {
        if (pageNumber < 1)
        {
            throw new DomainException("Warning page numbers start at 1.");
        }

        Code = Text.Required(code, nameof(code));
        Message = Text.Required(message, nameof(message));
        Field = field;
        PageNumber = pageNumber;
    }

    public string Code { get; }

    public string Message { get; }

    public FieldPath? Field { get; }

    public int? PageNumber { get; }
}

/// <summary>Why an extraction failed.</summary>
public sealed record ExtractionFailure
{
    public ExtractionFailure(string code, string message)
    {
        Code = Text.Required(code, nameof(code));
        Message = Text.Required(message, nameof(message));
    }

    public string Code { get; }

    public string Message { get; }
}

/// <summary>
/// Builds the canonical purchase order from the selected candidates of field resolutions, then normalises it
/// (<see cref="InheritHeaderCurrency"/>).
/// </summary>
public static class PurchaseOrderAssembler
{
    /// <summary>
    /// The header monetary fields that inherit the resolved document currency: subtotal, discount, tax, freight, other
    /// charges and grand total. Line-item amounts are deliberately not included.
    /// </summary>
    public static IReadOnlyList<FieldPath> CurrencyInheritingFields { get; } =
    [
        PurchaseOrderFields.Subtotal, PurchaseOrderFields.DiscountAmount, PurchaseOrderFields.TaxAmount,
        PurchaseOrderFields.FreightAmount, PurchaseOrderFields.OtherCharges, PurchaseOrderFields.GrandTotal,
    ];

    /// <summary>
    /// Applies the value of each resolution's selected candidate (unresolved fields stay absent), then lets the header
    /// amounts inherit the resolved document currency (<see cref="InheritHeaderCurrency"/>).
    /// </summary>
    /// <exception cref="DomainException">A resolution selects a candidate that does not exist for its field.</exception>
    public static PurchaseOrder Assemble(IReadOnlyList<FieldCandidate> candidates, IReadOnlyList<FieldResolution> resolutions)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(resolutions);

        var byId = candidates.ToDictionary(candidate => candidate.Id);
        var purchaseOrder = PurchaseOrder.Empty;
        foreach (var resolution in resolutions.Where(resolution => resolution.Outcome == FieldResolutionOutcome.Resolved))
        {
            if (!byId.TryGetValue(resolution.SelectedCandidateId!, out var selected) || selected.Field != resolution.Field)
            {
                throw new DomainException($"The selected candidate of '{resolution.Field}' does not exist for that field.");
            }

            purchaseOrder = PurchaseOrderFieldCatalog.SetValue(purchaseOrder, resolution.Field, selected.Value);
        }

        return InheritHeaderCurrency(purchaseOrder);
    }

    /// <summary>
    /// The purchase order with at least <paramref name="count"/> line items: rows whose fields were all unresolved get
    /// an empty line item, so every detected row stays visible at its index. Nothing is removed or changed.
    /// </summary>
    public static PurchaseOrder WithLineItemCount(PurchaseOrder purchaseOrder, int count)
    {
        ArgumentNullException.ThrowIfNull(purchaseOrder);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (purchaseOrder.LineItems.Count >= count)
        {
            return purchaseOrder;
        }

        var lines = purchaseOrder.LineItems.ToList();
        while (lines.Count < count)
        {
            lines.Add(new PurchaseOrderLineItem());
        }

        return new PurchaseOrder(purchaseOrder.Header, lines);
    }

    /// <summary>
    /// Canonical-model normalisation: when <see cref="PurchaseOrderHeader.Currency"/> is set (it is set only when
    /// <c>header.currency</c> was resolved, never when it is missing or ambiguous), every header amount in
    /// <see cref="CurrencyInheritingFields"/> without its own currency takes that currency. An amount's own (printed)
    /// currency is never replaced, and line items are not changed. Candidates and evidence are not touched: only the
    /// canonical model carries the inherited currency.
    /// </summary>
    public static PurchaseOrder InheritHeaderCurrency(PurchaseOrder purchaseOrder)
    {
        ArgumentNullException.ThrowIfNull(purchaseOrder);
        if (purchaseOrder.Header.Currency is null)
        {
            return purchaseOrder;
        }

        var result = purchaseOrder;
        foreach (var field in CurrencyInheritingFields)
        {
            if (PurchaseOrderFieldCatalog.GetValue(purchaseOrder, field) is { } value)
            {
                result = PurchaseOrderFieldCatalog.SetValue(result, field, Normalized(purchaseOrder, field, value));
            }
        }

        return result;
    }

    /// <summary>
    /// The value <paramref name="field"/> holds in the canonical model when its selected candidate carries
    /// <paramref name="candidateValue"/>: the candidate value itself, except that a header amount without a currency
    /// inherits the header currency of <paramref name="purchaseOrder"/> (see <see cref="InheritHeaderCurrency"/>).
    /// </summary>
    public static FieldValue Normalized(PurchaseOrder purchaseOrder, FieldPath field, FieldValue candidateValue)
    {
        ArgumentNullException.ThrowIfNull(purchaseOrder);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(candidateValue);

        return purchaseOrder.Header.Currency is { } currency
            && candidateValue.Money is { Currency: null } money
            && CurrencyInheritingFields.Contains(field)
                ? FieldValue.FromMoney(money with { Currency = currency })
                : candidateValue;
    }
}

/// <summary>
/// The state and outcome of extracting purchase-order data from one extracted document: the resolved purchase order,
/// all field candidates with their evidence, the resolution of each field, warnings, validation and failure details.
/// </summary>
/// <remarks>
/// <para>Immutable: lifecycle methods return a new result and enforce <see cref="PurchaseOrderExtractionLifecycle"/>.</para>
/// <para>
/// Invariants: candidate ids are unique; every resolution concerns a distinct field and only decides candidates of
/// that field; the purchase order's value of every resolved field equals the selected candidate's value, normalised by
/// <see cref="PurchaseOrderAssembler.Normalized"/> (a header amount without a currency carries the header currency when
/// one is set). Data is present only in finished states.
/// </para>
/// </remarks>
public sealed class PurchaseOrderExtractionResult
{
    private PurchaseOrderExtractionResult(
        PurchaseOrderExtractionId id,
        DocumentId? documentId,
        PurchaseOrderExtractionStatus status,
        PurchaseOrder? purchaseOrder,
        IReadOnlyList<FieldCandidate> candidates,
        IReadOnlyList<FieldResolution> resolutions,
        IReadOnlyList<ExtractionWarning> warnings,
        ValidationReport? validation,
        ExtractionFailure? failure,
        DateTimeOffset? startedAt,
        DateTimeOffset? finishedAt,
        IReadOnlyList<LineItemRow> lineItemRows)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        LineItemRows = (lineItemRows ?? throw new ArgumentNullException(nameof(lineItemRows))).ToList();
        DocumentId = documentId;
        Status = Enum.IsDefined(status) ? status : throw new DomainException("Unknown extraction status.");
        PurchaseOrder = purchaseOrder;
        Candidates = (candidates ?? throw new ArgumentNullException(nameof(candidates))).ToList();
        Resolutions = (resolutions ?? throw new ArgumentNullException(nameof(resolutions))).ToList();
        Warnings = (warnings ?? throw new ArgumentNullException(nameof(warnings))).ToList();
        Validation = validation;
        Failure = failure;
        StartedAt = startedAt;
        FinishedAt = finishedAt;

        ValidateState();
        ValidateReferences();
    }

    public PurchaseOrderExtractionId Id { get; }

    public DocumentId? DocumentId { get; }

    public PurchaseOrderExtractionStatus Status { get; }

    /// <summary>The resolved canonical purchase order (finished states except Failed, where it is optional).</summary>
    public PurchaseOrder? PurchaseOrder { get; }

    public IReadOnlyList<FieldCandidate> Candidates { get; }

    public IReadOnlyList<FieldResolution> Resolutions { get; }

    public IReadOnlyList<ExtractionWarning> Warnings { get; }

    /// <summary>Validation results, when validation was run.</summary>
    public ValidationReport? Validation { get; }

    public ExtractionFailure? Failure { get; }

    public DateTimeOffset? StartedAt { get; }

    public DateTimeOffset? FinishedAt { get; }

    /// <summary>
    /// Row-level provenance of the line items (<c>LineItemRows[i]</c> is <c>lineItems[i]</c>); every detected row is
    /// listed, even when none of its fields was resolved. Empty when no line-item table was found.
    /// </summary>
    public IReadOnlyList<LineItemRow> LineItemRows { get; }

    /// <summary>A new extraction that has not started.</summary>
    public static PurchaseOrderExtractionResult NotStarted(PurchaseOrderExtractionId id, DocumentId? documentId = null) =>
        new(id, documentId, PurchaseOrderExtractionStatus.NotStarted, null, [], [], [], null, null, null, null, []);

    /// <summary>
    /// Re-creates a result from stored or deserialised data, validating all invariants (no transition check).
    /// </summary>
    public static PurchaseOrderExtractionResult Restore(
        PurchaseOrderExtractionId id,
        DocumentId? documentId,
        PurchaseOrderExtractionStatus status,
        PurchaseOrder? purchaseOrder,
        IReadOnlyList<FieldCandidate> candidates,
        IReadOnlyList<FieldResolution> resolutions,
        IReadOnlyList<ExtractionWarning> warnings,
        ValidationReport? validation,
        ExtractionFailure? failure,
        DateTimeOffset? startedAt,
        DateTimeOffset? finishedAt,
        IReadOnlyList<LineItemRow>? lineItemRows = null) =>
        new(id, documentId, status, purchaseOrder, candidates, resolutions, warnings, validation, failure, startedAt, finishedAt, lineItemRows ?? []);

    /// <summary>NotStarted, PartiallyCompleted or RequiresReview → InProgress (a re-run starts from scratch).</summary>
    public PurchaseOrderExtractionResult Start(DateTimeOffset startedAt)
    {
        EnsureTransition(PurchaseOrderExtractionStatus.InProgress);
        return new(Id, DocumentId, PurchaseOrderExtractionStatus.InProgress, null, [], [], [], null, null, startedAt, null, []);
    }

    /// <summary>
    /// InProgress → Completed, PartiallyCompleted or RequiresReview, with the extracted data. The purchase order is
    /// assembled from the selected candidates, so data, candidates and resolutions are always consistent. With
    /// <paramref name="lineItemRows"/>, the purchase order has a line item for every row (empty when none of its fields
    /// was resolved), so <c>lineItems[i]</c> always exists for row <c>i</c>.
    /// </summary>
    public PurchaseOrderExtractionResult Finish(
        PurchaseOrderExtractionStatus outcome,
        IReadOnlyList<FieldCandidate> candidates,
        IReadOnlyList<FieldResolution> resolutions,
        IReadOnlyList<ExtractionWarning> warnings,
        ValidationReport? validation,
        DateTimeOffset finishedAt,
        IReadOnlyList<LineItemRow>? lineItemRows = null)
    {
        if (outcome is not (PurchaseOrderExtractionStatus.Completed or PurchaseOrderExtractionStatus.PartiallyCompleted or PurchaseOrderExtractionStatus.RequiresReview))
        {
            throw new DomainException("Finish requires Completed, PartiallyCompleted or RequiresReview.");
        }

        EnsureTransition(outcome);
        var rows = lineItemRows ?? [];
        var purchaseOrder = PurchaseOrderAssembler.WithLineItemCount(PurchaseOrderAssembler.Assemble(candidates, resolutions), rows.Count);
        return new(Id, DocumentId, outcome, purchaseOrder, candidates, resolutions, warnings, validation, null, StartedAt, finishedAt, rows);
    }

    /// <summary>
    /// NotStarted or InProgress → Failed. Candidates and warnings collected before the failure may be attached for
    /// diagnosis; no purchase order or resolutions are kept.
    /// </summary>
    public PurchaseOrderExtractionResult Fail(
        ExtractionFailure failure,
        DateTimeOffset finishedAt,
        IReadOnlyList<FieldCandidate>? candidates = null,
        IReadOnlyList<ExtractionWarning>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(failure);
        EnsureTransition(PurchaseOrderExtractionStatus.Failed);
        return new(Id, DocumentId, PurchaseOrderExtractionStatus.Failed, null, candidates ?? [], [], warnings ?? [], null, failure, StartedAt, finishedAt, []);
    }

    /// <summary>RequiresReview → Completed after review (the review workflow itself is a later phase).</summary>
    public PurchaseOrderExtractionResult Approve(DateTimeOffset approvedAt)
    {
        if (Status != PurchaseOrderExtractionStatus.RequiresReview)
        {
            throw new DomainException($"Only a result that requires review can be approved (status {Status}).");
        }

        return new(Id, DocumentId, PurchaseOrderExtractionStatus.Completed, PurchaseOrder, Candidates, Resolutions, Warnings, Validation, null, StartedAt, approvedAt, LineItemRows);
    }

    /// <summary>The candidates proposed for <paramref name="field"/>.</summary>
    public IReadOnlyList<FieldCandidate> CandidatesFor(FieldPath field) => Candidates.Where(candidate => candidate.Field == field).ToList();

    /// <summary>The resolution of <paramref name="field"/>, if the field was resolved at all.</summary>
    public FieldResolution? ResolutionFor(FieldPath field) => Resolutions.FirstOrDefault(resolution => resolution.Field == field);

    /// <summary>The selected candidate of <paramref name="field"/> (value and evidence), if any.</summary>
    public FieldCandidate? SelectedCandidateFor(FieldPath field) =>
        ResolutionFor(field)?.SelectedCandidateId is { } id ? Candidates.First(candidate => candidate.Id == id) : null;

    private void EnsureTransition(PurchaseOrderExtractionStatus target)
    {
        if (!PurchaseOrderExtractionLifecycle.CanTransition(Status, target))
        {
            throw new DomainException($"An extraction cannot move from {Status} to {target}.");
        }
    }

    private void ValidateState()
    {
        var finished = PurchaseOrderExtractionLifecycle.IsFinished(Status);
        var failed = Status == PurchaseOrderExtractionStatus.Failed;

        if (Status != PurchaseOrderExtractionStatus.NotStarted && StartedAt is null && !(failed && FinishedAt is not null))
        {
            throw new DomainException("A started extraction needs a start time.");
        }

        if (finished != FinishedAt.HasValue)
        {
            throw new DomainException("Exactly the finished states have a finish time.");
        }

        if (failed != (Failure is not null))
        {
            throw new DomainException("Exactly the Failed state carries failure details.");
        }

        if (finished && !failed && PurchaseOrder is null)
        {
            throw new DomainException($"A {Status} extraction needs its purchase order data.");
        }

        if (!finished && (PurchaseOrder is not null || Candidates.Count > 0 || Resolutions.Count > 0 || Validation is not null || LineItemRows.Count > 0))
        {
            throw new DomainException($"A {Status} extraction cannot carry extracted data yet.");
        }

        if (failed && LineItemRows.Count > 0)
        {
            throw new DomainException("A failed extraction carries no line-item rows.");
        }

        if (StartedAt is { } started && FinishedAt is { } ended && ended < started)
        {
            throw new DomainException("An extraction cannot finish before it started.");
        }
    }

    private void ValidateReferences()
    {
        if (Candidates.Any(candidate => candidate is null) || Resolutions.Any(resolution => resolution is null) || Warnings.Any(warning => warning is null))
        {
            throw new DomainException("Candidates, resolutions and warnings must not be null.");
        }

        var byId = new Dictionary<CandidateId, FieldCandidate>();
        foreach (var candidate in Candidates)
        {
            if (!byId.TryAdd(candidate.Id, candidate))
            {
                throw new DomainException("Candidate ids must be unique.");
            }
        }

        if (Resolutions.Select(resolution => resolution.Field).Distinct().Count() != Resolutions.Count)
        {
            throw new DomainException("Each field can be resolved only once.");
        }

        if (LineItemRows.Any(row => row is null) || !LineItemRows.Select(row => row.Index).SequenceEqual(Enumerable.Range(0, LineItemRows.Count)))
        {
            throw new DomainException("Line-item rows must be numbered 0, 1, 2 … in order.");
        }

        if (PurchaseOrder is not null && PurchaseOrder.LineItems.Count < LineItemRows.Count)
        {
            throw new DomainException("Every line-item row needs its line item in the purchase order.");
        }

        foreach (var resolution in Resolutions)
        {
            foreach (var decision in resolution.Decisions)
            {
                if (!byId.TryGetValue(decision.CandidateId, out var candidate) || candidate.Field != resolution.Field)
                {
                    throw new DomainException($"The resolution of '{resolution.Field}' decides a candidate that does not belong to that field.");
                }
            }

            // The model holds the selected candidate's value as normalised by the assembler: a header amount without a
            // currency must carry the header currency when one is set (and must not otherwise differ).
            if (resolution.Outcome == FieldResolutionOutcome.Resolved && PurchaseOrder is not null
                && !Equals(
                    PurchaseOrderFieldCatalog.GetValue(PurchaseOrder, resolution.Field),
                    PurchaseOrderAssembler.Normalized(PurchaseOrder, resolution.Field, byId[resolution.SelectedCandidateId!].Value)))
            {
                throw new DomainException($"The purchase order value of '{resolution.Field}' differs from its selected candidate.");
            }
        }
    }
}
