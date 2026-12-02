using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

/// <summary>
/// One Sales Order integration of an approved snapshot (table <c>integration_jobs</c>): the transactional outbox
/// written in the approval commit. <see cref="IdempotencyKey"/> (document id + snapshot hash) is unique, so the same
/// approval is never queued twice; the target uses it to find an order created by an earlier, interrupted attempt.
/// </summary>
public sealed class IntegrationJobEntity
{
    public long Id { get; set; }

    public Guid DocumentId { get; set; }

    public Guid SnapshotId { get; set; }

    /// <summary>The configured target when the job was queued (for example <c>NoOp</c>, later <c>EpicorSalesOrder</c>).</summary>
    public string TargetKind { get; set; } = string.Empty;

    public string IdempotencyKey { get; set; } = string.Empty;

    public IntegrationJobStatus Status { get; set; } = IntegrationJobStatus.Pending;

    public int AttemptCount { get; set; }

    public DateTimeOffset AvailableAt { get; set; }

    public string? LockedBy { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    public string? LastErrorCode { get; set; }

    public string? LastErrorMessage { get; set; }

    /// <summary>The created order in the target system (Epicor: the Sales Order number).</summary>
    public string? ExternalId { get; set; }

    public string? ExternalDisplayNumber { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public uint Version { get; set; }
}

/// <summary>One attempt of an integration job (table <c>integration_attempts</c>, append-only).</summary>
public sealed class IntegrationAttemptEntity
{
    public long Id { get; set; }

    public long JobId { get; set; }

    public int AttemptNumber { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset FinishedAt { get; set; }

    public IntegrationAttemptOutcome Outcome { get; set; }

    public string? ErrorCode { get; set; }

    /// <summary>A short, sanitised message (never request or response bodies, never credentials).</summary>
    public string? ErrorMessage { get; set; }

    public string? ExternalId { get; set; }
}
