using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Integration;

/// <summary>
/// Sales Order integration settings (Phase 1H), bound from <c>Integration</c>. The API and the Worker must use the same
/// values: the API (and the rule engine in the Worker) writes the outbox job on approval, the Worker sends it.
/// </summary>
public sealed class IntegrationOptions
{
    public const string SectionName = "Integration";

    /// <summary>The only target available before Epicor connectivity: accepts every valid order, sends nothing.</summary>
    public const string NoOpTarget = "NoOp";

    /// <summary>When false (default), approvals do not queue an integration and the integration status stays NotRequested.</summary>
    public bool Enabled { get; set; }

    /// <summary>The Sales Order target (<see cref="ISalesOrderGateway.TargetKind"/>). Release 1: <c>NoOp</c>.</summary>
    public string Target { get; set; } = NoOpTarget;

    public int PollIntervalSeconds { get; set; } = 10;

    public int LeaseMinutes { get; set; } = 10;

    /// <summary>Attempts before a temporarily failing job becomes Failed.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>First retry delay; doubles per attempt.</summary>
    public int RetryDelaySeconds { get; set; } = 60;
}

/// <summary>The customer as the target needs it (Epicor company and customer id or number).</summary>
public sealed record IntegrationCustomer(Guid Id, string Code, string Name, string? EpicorCompany, string? EpicorCustId, int? EpicorCustNum);

/// <summary>
/// One Sales Order to create: the frozen approved snapshot (never live values), the customer PO number as the order
/// reference, the customer and the idempotency key (document id + snapshot hash) the target uses to avoid duplicates.
/// </summary>
public sealed record SalesOrderRequest(
    Guid DocumentId,
    Guid SnapshotId,
    string IdempotencyKey,
    string CustomerPoNumber,
    PurchaseOrderDto PurchaseOrder,
    IntegrationCustomer Customer);

/// <summary>The created document in the target system, target-neutral.</summary>
public sealed record ExternalDocumentReference(string TargetKind, string ExternalId, string? DisplayNumber);

/// <summary>The outcome of a submission: a reference, or a failure that is permanent or may be retried.</summary>
public sealed record SalesOrderResult(ExternalDocumentReference? Reference, string? ErrorCode, string? ErrorMessage, bool Permanent)
{
    public bool Succeeded => Reference is not null;

    public static SalesOrderResult Success(ExternalDocumentReference reference) => new(reference, null, null, false);

    public static SalesOrderResult PermanentFailure(string code, string message) => new(null, code, message, true);

    public static SalesOrderResult TransientFailure(string code, string message) => new(null, code, message, false);
}

/// <summary>
/// A Sales Order target (one implementation per target, selected by <see cref="IntegrationOptions.Target"/>). The real
/// Epicor adapter (REST, <c>Erp.BO.SalesOrderSvc</c>) implements this later; Phase 1H has no connectivity.
/// </summary>
public interface ISalesOrderGateway
{
    string TargetKind { get; }

    /// <summary>An order already created for <paramref name="idempotencyKey"/> (a retry after an unknown outcome).</summary>
    Task<ExternalDocumentReference?> FindExistingAsync(string idempotencyKey, CancellationToken cancellationToken);

    Task<SalesOrderResult> SubmitAsync(SalesOrderRequest request, CancellationToken cancellationToken);
}

public sealed record ClaimedIntegrationJob(long JobId, Guid DocumentId, Guid SnapshotId, string IdempotencyKey, string TargetKind, int AttemptCount, DateTimeOffset StartedAt);

/// <summary>The approved snapshot and customer of a job, as stored.</summary>
public sealed record IntegrationJobSource(string PurchaseOrderJson, string CustomerPoNumber, IntegrationCustomer? Customer);

/// <summary>Finishes an attempt: the attempt row, the job and the document's integration status, in one commit.</summary>
public sealed record IntegrationAttemptResult(
    ClaimedIntegrationJob Job,
    IntegrationAttemptOutcome Outcome,
    DateTimeOffset FinishedAt,
    ExternalDocumentReference? Reference,
    string? ErrorCode,
    string? ErrorMessage,
    DateTimeOffset? RetryAt);

public sealed record IntegrationAttemptView(
    int AttemptNumber,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IntegrationAttemptOutcome Outcome,
    string? ErrorCode,
    string? ErrorMessage,
    string? ExternalId);

public sealed record IntegrationJobView(
    long Id,
    Guid DocumentId,
    string DocumentFileName,
    string CustomerPoNumber,
    Guid SnapshotId,
    string TargetKind,
    IntegrationJobStatus Status,
    int AttemptCount,
    DateTimeOffset AvailableAt,
    string? LastErrorCode,
    string? LastErrorMessage,
    string? ExternalId,
    string? ExternalDisplayNumber,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    IReadOnlyList<IntegrationAttemptView> Attempts);

public interface IIntegrationStore
{
    /// <summary>Claims the oldest due job (pending and due, or running with an expired lease); marks the document in progress.</summary>
    Task<ClaimedIntegrationJob?> TryClaimNextAsync(string workerId, DateTimeOffset now, TimeSpan lease, CancellationToken cancellationToken);

    Task<IntegrationJobSource> GetSourceAsync(ClaimedIntegrationJob job, CancellationToken cancellationToken);

    /// <summary>Stages the attempt result (attempt row, job, document status and transition on a final outcome).</summary>
    Task StageResultAsync(IntegrationAttemptResult result, CancellationToken cancellationToken);

    Task<PagedResult<IntegrationJobView>> ListAsync(IntegrationJobStatus? status, Guid? documentId, int page, int pageSize, CancellationToken cancellationToken);

    Task<IntegrationJobView?> GetAsync(long jobId, CancellationToken cancellationToken);

    /// <summary>Stages a Failed job as Pending again (attempt counter reset); false when it does not exist or is not Failed.</summary>
    Task<bool> StageRetryAsync(long jobId, Guid userId, DateTimeOffset now, CancellationToken cancellationToken);
}
