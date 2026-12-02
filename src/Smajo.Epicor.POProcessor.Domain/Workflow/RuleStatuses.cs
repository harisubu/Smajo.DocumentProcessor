namespace Smajo.Epicor.POProcessor.Domain.Workflow;

// Phase 1G-2 customer rules. Names are persisted as text, so members must never be renamed.

/// <summary>What a customer rule does when its conditions match and every guard rail passes.</summary>
public enum RuleAction
{
    AutoApprove = 1,
    AutoReject = 2,
}

/// <summary><c>Active</c> rules act; <c>Shadow</c> rules are only evaluated and recorded (testing a rule safely).</summary>
public enum RuleMode
{
    Active = 1,
    Shadow = 2,
}

/// <summary>The result of evaluating one rule version against one document.</summary>
public enum RuleEvaluationOutcome
{
    /// <summary>The rule matched, the guard rails passed and its action was applied.</summary>
    Applied = 1,

    /// <summary>A shadow rule matched and passed the guard rails; nothing was changed.</summary>
    ShadowMatched = 2,

    /// <summary>At least one condition did not match.</summary>
    NotMatched = 3,

    /// <summary>The conditions matched, but a guard rail prevented the action.</summary>
    BlockedByGuard = 4,

    /// <summary>The rule matched, but a higher-priority rule had already acted.</summary>
    Superseded = 5,
}
