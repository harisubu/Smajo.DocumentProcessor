using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Rules;

public sealed record RuleVersionView(
    Guid Id,
    int VersionNumber,
    IReadOnlyList<RuleCondition> Conditions,
    string? RejectReason,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset? EffectiveTo,
    string? Comment,
    DateTimeOffset CreatedAt,
    Guid? CreatedBy);

public sealed record RuleSummary(
    Guid Id,
    Guid CustomerId,
    string CustomerName,
    string Name,
    RuleAction Action,
    RuleMode Mode,
    int Priority,
    bool IsEnabled,
    int LatestVersionNumber,
    string ETag);

public sealed record RuleDetail(
    Guid Id,
    Guid CustomerId,
    string CustomerName,
    string Name,
    RuleAction Action,
    RuleMode Mode,
    int Priority,
    bool IsEnabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<RuleVersionView> Versions,
    string ETag);

/// <summary>
/// A new rule with its first version. New rules start in <c>Shadow</c> mode unless stated otherwise, so their effect
/// can be observed before they act. <c>RejectReason</c> is required for <c>AutoReject</c>.
/// </summary>
public sealed record RuleInput(
    Guid CustomerId,
    string? Name,
    RuleAction Action,
    IReadOnlyList<RuleCondition>? Conditions,
    RuleMode Mode = RuleMode.Shadow,
    int Priority = 100,
    bool IsEnabled = true,
    string? RejectReason = null,
    DateTimeOffset? EffectiveFrom = null,
    DateTimeOffset? EffectiveTo = null);

/// <summary>Rule metadata; conditions change only through a new version.</summary>
public sealed record RuleUpdate(string? Name, RuleMode Mode, int Priority, bool IsEnabled);

public sealed record RuleVersionInput(
    IReadOnlyList<RuleCondition>? Conditions,
    string? RejectReason = null,
    DateTimeOffset? EffectiveFrom = null,
    DateTimeOffset? EffectiveTo = null,
    string? Comment = null);

/// <summary>The version of an enabled rule that is effective at a given time.</summary>
public sealed record EffectiveRule(
    Guid RuleId,
    Guid VersionId,
    int VersionNumber,
    string Name,
    RuleAction Action,
    RuleMode Mode,
    int Priority,
    IReadOnlyList<RuleCondition> Conditions,
    string? RejectReason);

public sealed record NewRule(Guid Id, Guid CustomerId, string Name, RuleAction Action, RuleMode Mode, int Priority, bool IsEnabled, DateTimeOffset CreatedAt, Guid CreatedBy);

public sealed record NewRuleVersion(
    Guid Id,
    Guid RuleId,
    int VersionNumber,
    IReadOnlyList<RuleCondition> Conditions,
    string? RejectReason,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset? EffectiveTo,
    string? Comment,
    DateTimeOffset CreatedAt,
    Guid CreatedBy);

public sealed record NewRuleEvaluation(
    Guid DocumentId,
    EffectiveRule Rule,
    RuleEvaluationOutcome Outcome,
    IReadOnlyList<ConditionResult> ConditionResults,
    IReadOnlyList<string> GuardFailures,
    DateTimeOffset EvaluatedAt);

public sealed record RuleEvaluationView(
    long Id,
    Guid DocumentId,
    Guid RuleId,
    string RuleName,
    Guid RuleVersionId,
    int VersionNumber,
    RuleAction Action,
    RuleMode Mode,
    RuleEvaluationOutcome Outcome,
    IReadOnlyList<ConditionResult> ConditionResults,
    IReadOnlyList<string> GuardFailures,
    DateTimeOffset EvaluatedAt);

/// <summary>A processed document of the customer, as a dry run sees it (the values at processing time).</summary>
public sealed record SimulationDocument(
    Guid DocumentId,
    string FileName,
    DocumentReviewStatus? ReviewStatus,
    bool IsCorrected,
    CustomerMatchStatus CustomerMatchStatus,
    string ExtractionResultJson);

public sealed record SimulatedDocument(
    Guid DocumentId,
    string FileName,
    DocumentReviewStatus? CurrentReviewStatus,
    RuleEvaluationOutcome Outcome,
    IReadOnlyList<ConditionResult> ConditionResults,
    IReadOnlyList<string> GuardFailures);

/// <summary>
/// Dry run of one rule version over the customer's documents processed since <c>From</c>, using their values at
/// processing time. <c>WouldApply</c> counts documents the rule would have acted on. Nothing is written.
/// </summary>
public sealed record RuleSimulation(
    Guid RuleId,
    Guid VersionId,
    int VersionNumber,
    RuleAction Action,
    DateTimeOffset From,
    int Evaluated,
    int WouldApply,
    int BlockedByGuard,
    int NotMatched,
    IReadOnlyList<SimulatedDocument> Documents);

public interface IRuleStore
{
    Task<PagedResult<RuleSummary>> ListAsync(Guid? customerId, int page, int pageSize, CancellationToken cancellationToken);

    Task<RuleDetail?> GetAsync(Guid ruleId, CancellationToken cancellationToken);

    void AddRule(NewRule rule, NewRuleVersion firstVersion);

    Task<bool> StageUpdateAsync(Guid ruleId, uint? expectedVersion, RuleUpdate update, Guid updatedBy, DateTimeOffset updatedAt, CancellationToken cancellationToken);

    void AddVersion(NewRuleVersion version);

    /// <summary>Enabled rules of the customer with their version effective at <paramref name="at"/>, by priority.</summary>
    Task<IReadOnlyList<EffectiveRule>> GetEffectiveRulesAsync(Guid customerId, DateTimeOffset at, CancellationToken cancellationToken);

    void AddEvaluations(IEnumerable<NewRuleEvaluation> evaluations);

    Task<PagedResult<RuleEvaluationView>> GetEvaluationsAsync(Guid? ruleId, Guid? documentId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>The customer's processed documents since <paramref name="from"/>, newest first, at most <paramref name="max"/>.</summary>
    Task<IReadOnlyList<SimulationDocument>> GetSimulationDocumentsAsync(Guid customerId, DateTimeOffset from, int max, CancellationToken cancellationToken);
}
