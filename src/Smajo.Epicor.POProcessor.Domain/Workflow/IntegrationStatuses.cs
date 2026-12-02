namespace Smajo.Epicor.POProcessor.Domain.Workflow;

// Phase 1H: the Sales Order integration outbox. Names are persisted as text, so members must never be renamed.

/// <summary>The state of one integration job (one approved snapshot sent to one target).</summary>
public enum IntegrationJobStatus
{
    /// <summary>Waiting to be claimed (new, or after a temporary failure at its next attempt time).</summary>
    Pending = 1,

    /// <summary>Claimed by a worker; claimable again when its lease expires (crashed worker).</summary>
    Running = 2,

    /// <summary>The target accepted the Sales Order; the external reference is stored.</summary>
    Succeeded = 3,

    /// <summary>Permanent failure or retries exhausted; an Administrator may queue it again.</summary>
    Failed = 4,
}

/// <summary>The result of one integration attempt.</summary>
public enum IntegrationAttemptOutcome
{
    Succeeded = 1,

    /// <summary>Retried automatically with back-off (target unreachable, timeout, unexpected error).</summary>
    TransientFailure = 2,

    /// <summary>Not retried automatically (missing customer reference, rejected by the target).</summary>
    PermanentFailure = 3,
}
