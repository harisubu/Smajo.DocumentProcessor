using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

/// <summary>
/// A customer rule (table <c>customer_rules</c>): what it does, whether it acts or only shadows, its priority and
/// enabled flag. Its conditions and effective period live in immutable versions.
/// </summary>
public sealed class CustomerRuleEntity
{
    public Guid Id { get; set; }

    public Guid CustomerId { get; set; }

    public string Name { get; set; } = string.Empty;

    public RuleAction Action { get; set; }

    public RuleMode Mode { get; set; } = RuleMode.Shadow;

    /// <summary>Lower values are evaluated first; the first applicable active rule acts.</summary>
    public int Priority { get; set; }

    public bool IsEnabled { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset? UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    public uint Version { get; set; }
}

/// <summary>
/// An immutable rule version (table <c>customer_rule_versions</c>, append-only): conditions, rejection reason and
/// effective period. Evaluations and automatic transitions refer to the exact version that decided.
/// </summary>
public sealed class CustomerRuleVersionEntity
{
    public Guid Id { get; set; }

    public Guid RuleId { get; set; }

    /// <summary>1, 2, … per rule.</summary>
    public int VersionNumber { get; set; }

    /// <summary>JSON (jsonb): array of <c>RuleCondition</c>.</summary>
    public string Conditions { get; set; } = "[]";

    /// <summary>The comment of an automatic rejection.</summary>
    public string? RejectReason { get; set; }

    public DateTimeOffset EffectiveFrom { get; set; }

    /// <summary>Exclusive; null = open-ended.</summary>
    public DateTimeOffset? EffectiveTo { get; set; }

    public string? Comment { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }
}

/// <summary>One evaluation of a rule version against a document (table <c>rule_evaluations</c>, append-only).</summary>
public sealed class RuleEvaluationEntity
{
    public long Id { get; set; }

    public Guid DocumentId { get; set; }

    public Guid RuleId { get; set; }

    public Guid RuleVersionId { get; set; }

    public RuleAction Action { get; set; }

    public RuleMode Mode { get; set; }

    public RuleEvaluationOutcome Outcome { get; set; }

    /// <summary>JSON (jsonb): array of <c>ConditionResult</c>.</summary>
    public string ConditionResults { get; set; } = "[]";

    public string[] GuardFailures { get; set; } = [];

    public DateTimeOffset EvaluatedAt { get; set; }
}
