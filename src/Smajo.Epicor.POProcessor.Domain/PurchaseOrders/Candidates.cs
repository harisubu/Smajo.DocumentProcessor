using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

/// <summary>
/// A proposed value for one field, produced by one extraction strategy, with the evidence supporting it.
/// A field may have several candidates (for example a PO number in the header and again in the footer).
/// </summary>
/// <remarks>
/// A candidate is a proposal, not a decision: whether it is selected or rejected is recorded in a
/// <see cref="FieldResolution"/>. It is also not a validated business value: validation is reported separately.
/// </remarks>
public sealed record FieldCandidate
{
    public FieldCandidate(
        CandidateId id,
        FieldPath field,
        FieldValue value,
        IReadOnlyList<FieldEvidence> evidence,
        ExtractionStrategyId strategyId,
        ExtractionConfidence? confidence = null,
        string? rawText = null)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(strategyId);

        if (value.Kind != field.Kind)
        {
            throw new DomainException($"Field '{field}' holds {field.Kind} values, not {value.Kind}.");
        }

        if (evidence.Count == 0 || evidence.Any(item => item is null))
        {
            throw new DomainException("A candidate needs at least one evidence record.");
        }

        Id = id;
        Field = field;
        Value = value;
        Evidence = evidence.ToList();
        StrategyId = strategyId;
        Confidence = confidence;
        RawText = Text.Optional(rawText, nameof(rawText));
    }

    public CandidateId Id { get; }

    public FieldPath Field { get; }

    /// <summary>The interpreted (typed) value.</summary>
    public FieldValue Value { get; }

    /// <summary>The text the value was interpreted from (for example "15.03.2026"), when it differs from the evidence text.</summary>
    public string? RawText { get; }

    /// <summary>One or more places supporting the value, possibly on different pages.</summary>
    public IReadOnlyList<FieldEvidence> Evidence { get; }

    public ExtractionStrategyId StrategyId { get; }

    /// <summary>The strategy's own confidence; null when it cannot estimate one (not the same as 0).</summary>
    public ExtractionConfidence? Confidence { get; }

    /// <summary>All pages on which the candidate has evidence, ascending.</summary>
    public IReadOnlyList<int> PageNumbers => Evidence.Select(item => item.PageNumber).Distinct().Order().ToList();
}

/// <summary>The decision about one candidate of a field.</summary>
public enum CandidateDecisionStatus
{
    /// <summary>Not decided (for example left for human review).</summary>
    Undecided = 1,

    /// <summary>Chosen as the field value.</summary>
    Selected = 2,

    /// <summary>Explicitly rejected; a reason is required.</summary>
    Rejected = 3,
}

/// <summary>The decision about one candidate, with the reason when rejected.</summary>
public sealed record CandidateDecision
{
    public CandidateDecision(CandidateId candidateId, CandidateDecisionStatus status, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(candidateId);
        if (!Enum.IsDefined(status))
        {
            throw new DomainException("Unknown candidate decision status.");
        }

        Reason = Text.Optional(reason, nameof(reason));
        if (status == CandidateDecisionStatus.Rejected && Reason is null)
        {
            throw new DomainException("A rejected candidate needs a reason.");
        }

        CandidateId = candidateId;
        Status = status;
    }

    public CandidateId CandidateId { get; }

    public CandidateDecisionStatus Status { get; }

    public string? Reason { get; }
}

/// <summary>Outcome of resolving one field.</summary>
public enum FieldResolutionOutcome
{
    /// <summary>One candidate was selected.</summary>
    Resolved = 1,

    /// <summary>Several plausible candidates remain; no value was selected (needs review).</summary>
    Ambiguous = 2,

    /// <summary>No candidate exists for the field.</summary>
    NoCandidate = 3,

    /// <summary>All candidates were rejected.</summary>
    AllRejected = 4,
}

/// <summary>
/// How one field was resolved: the decision for each of its candidates, the selected candidate (if any) and a
/// human-readable explanation, so that every resolved value can be explained and reviewed.
/// </summary>
public sealed record FieldResolution
{
    public FieldResolution(
        FieldPath field,
        FieldResolutionOutcome outcome,
        IReadOnlyList<CandidateDecision> decisions,
        string explanation,
        ExtractionStrategyId? resolvedBy = null)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(decisions);
        if (!Enum.IsDefined(outcome))
        {
            throw new DomainException("Unknown resolution outcome.");
        }

        if (decisions.Any(decision => decision is null) || decisions.Select(decision => decision.CandidateId).Distinct().Count() != decisions.Count)
        {
            throw new DomainException("A resolution must decide each candidate at most once.");
        }

        var selected = decisions.Where(decision => decision.Status == CandidateDecisionStatus.Selected).ToList();
        var valid = outcome switch
        {
            FieldResolutionOutcome.Resolved => selected.Count == 1,
            FieldResolutionOutcome.Ambiguous => selected.Count == 0 && decisions.Count(decision => decision.Status == CandidateDecisionStatus.Undecided) >= 2,
            FieldResolutionOutcome.NoCandidate => decisions.Count == 0,
            FieldResolutionOutcome.AllRejected => decisions.Count > 0 && decisions.All(decision => decision.Status == CandidateDecisionStatus.Rejected),
            _ => false,
        };

        if (!valid)
        {
            throw new DomainException(outcome switch
            {
                FieldResolutionOutcome.Resolved => "A resolved field must select exactly one candidate.",
                FieldResolutionOutcome.Ambiguous => "An ambiguous field must leave at least two candidates undecided and select none.",
                FieldResolutionOutcome.NoCandidate => "A field without candidates cannot have decisions.",
                _ => "All candidates of an 'all rejected' field must be rejected.",
            });
        }

        Field = field;
        Outcome = outcome;
        Decisions = decisions.ToList();
        Explanation = Text.Required(explanation, nameof(explanation));
        ResolvedBy = resolvedBy;
    }

    public FieldPath Field { get; }

    public FieldResolutionOutcome Outcome { get; }

    public IReadOnlyList<CandidateDecision> Decisions { get; }

    /// <summary>Why the outcome was reached, for review (for example "selected the header occurrence").</summary>
    public string Explanation { get; }

    /// <summary>The resolver that made the decisions, when known.</summary>
    public ExtractionStrategyId? ResolvedBy { get; }

    /// <summary>The selected candidate, when <see cref="Outcome"/> is <see cref="FieldResolutionOutcome.Resolved"/>.</summary>
    public CandidateId? SelectedCandidateId =>
        Decisions.FirstOrDefault(decision => decision.Status == CandidateDecisionStatus.Selected)?.CandidateId;
}
