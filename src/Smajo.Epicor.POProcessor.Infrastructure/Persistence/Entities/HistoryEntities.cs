using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

// Append-only history. The database rejects UPDATE, DELETE and TRUNCATE on these tables (trigger
// po_processor.reject_modification), except approved_snapshots, whose is_active flag may be cleared.

/// <summary>
/// One corrected field (table <c>purchase_order_corrections</c>, append-only). Values are JSON in the
/// <c>FieldValueDto</c> shape; a null value means "no value".
/// </summary>
public sealed class PurchaseOrderCorrectionEntity
{
    public long Id { get; set; }

    public Guid DocumentId { get; set; }

    /// <summary>Corrections submitted together share a batch id (one transaction, one status transition).</summary>
    public Guid CorrectionBatchId { get; set; }

    /// <summary>The field path, for example <c>header.purchaseOrderNumber</c> or <c>lineItems[2].unitPrice</c>.</summary>
    public string FieldPath { get; set; } = string.Empty;

    /// <summary>The line index of a line-item field, otherwise null.</summary>
    public int? LineIndex { get; set; }

    /// <summary>JSON (jsonb): the value in the original extraction (null when none was resolved).</summary>
    public string? OriginalValue { get; set; }

    /// <summary>JSON (jsonb): the current value before this correction (differs from the original after earlier corrections).</summary>
    public string? PreviousValue { get; set; }

    /// <summary>JSON (jsonb): the new value (null clears the field).</summary>
    public string? CorrectedValue { get; set; }

    /// <summary>The extraction candidate the reviewer chose, when the value came from one (evidence link).</summary>
    public Guid? SourceCandidateId { get; set; }

    /// <summary>Mandatory reason for the correction.</summary>
    public string Comment { get; set; } = string.Empty;

    public Guid CorrectedBy { get; set; }

    public DateTimeOffset CorrectedAt { get; set; }
}

/// <summary>
/// One status transition of a document in any status dimension (table <c>document_status_transitions</c>,
/// append-only). Covers approvals, rejections, correction requests, corrections and automatic transitions.
/// </summary>
public sealed class DocumentStatusTransitionEntity
{
    public long Id { get; set; }

    public Guid DocumentId { get; set; }

    public WorkflowStatusKind StatusKind { get; set; }

    /// <summary>Status name before the transition; null for the first status of a dimension.</summary>
    public string? FromStatus { get; set; }

    public string ToStatus { get; set; } = string.Empty;

    public WorkflowAction Action { get; set; }

    /// <summary>Required for <see cref="WorkflowAction.Reject"/>, <see cref="WorkflowAction.RequestCorrection"/> and <see cref="WorkflowAction.Correct"/>.</summary>
    public string? Comment { get; set; }

    public ActorType ActorType { get; set; }

    public Guid? ActorUserId { get; set; }

    /// <summary>The rule version that acted (customer rules, Phase 1G).</summary>
    public Guid? RuleVersionId { get; set; }

    public DateTimeOffset OccurredAt { get; set; }
}

/// <summary>
/// The purchase order exactly as approved (table <c>approved_snapshots</c>): the source for the Epicor Sales Order.
/// The business key (<see cref="CustomerKey"/>, <see cref="NormalizedCustomerPoNumber"/>) is unique among active
/// snapshots, so the same customer PO can never be approved, and therefore never be sent to Epicor, twice.
/// </summary>
public sealed class ApprovedSnapshotEntity
{
    public Guid Id { get; set; }

    public Guid DocumentId { get; set; }

    /// <summary>JSON (jsonb), <c>PurchaseOrderDto</c>: the approved current values.</summary>
    public string PurchaseOrder { get; set; } = string.Empty;

    public Guid? CustomerId { get; set; }

    /// <summary>
    /// <c>customer:{customerId}</c> when a customer is assigned, otherwise <c>unmapped:{normalised buyer identifier}</c>.
    /// </summary>
    public string CustomerKey { get; set; } = string.Empty;

    /// <summary>The customer PO number as approved (the Sales Order's customer PO reference).</summary>
    public string CustomerPoNumber { get; set; } = string.Empty;

    public string NormalizedCustomerPoNumber { get; set; } = string.Empty;

    /// <summary>Lower-case hex SHA-256 of <see cref="PurchaseOrder"/>.</summary>
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>The approving user; null for an automatic approval by a rule.</summary>
    public Guid? ApprovedBy { get; set; }

    /// <summary>The rule version that approved automatically (Phase 1G-2); null for a user approval.</summary>
    public Guid? ApprovedByRuleVersionId { get; set; }

    public DateTimeOffset ApprovedAt { get; set; }

    /// <summary>False once an approval is voided; releases the business key. The only column that may change.</summary>
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// A cross-cutting audit event (table <c>audit_events</c>, append-only). Deliberately without foreign keys, so audit
/// history is independent of the current data.
/// </summary>
public sealed class AuditEventEntity
{
    public long Id { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public ActorType ActorType { get; set; }

    public Guid? ActorUserId { get; set; }

    /// <summary>The actor's roles at the time of the event.</summary>
    public string[] ActorRoles { get; set; } = [];

    /// <summary>For example <c>Document.Uploaded</c>, <c>Field.Corrected</c>, <c>User.RolesChanged</c>.</summary>
    public string EventType { get; set; } = string.Empty;

    public string EntityType { get; set; } = string.Empty;

    public string EntityId { get; set; } = string.Empty;

    public Guid? DocumentId { get; set; }

    /// <summary>The request trace id (the <c>traceId</c> of ProblemDetails responses).</summary>
    public string? CorrelationId { get; set; }

    /// <summary>JSON (jsonb): before/after values and the comment. Never passwords or tokens.</summary>
    public string? Data { get; set; }
}
