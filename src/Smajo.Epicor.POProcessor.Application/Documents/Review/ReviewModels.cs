using System.Text.Json;
using Smajo.Epicor.POProcessor.Application.Documents.Retrieval;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Documents.Review;

/// <summary>
/// One field correction: either a new <see cref="Value"/> (null clears the field) or the id of an extraction
/// <see cref="CandidateId"/> whose value is taken (evidence link). Not both.
/// </summary>
public sealed record FieldCorrectionInput(string Field, FieldValueDto? Value, Guid? CandidateId);

public enum ReviewError
{
    /// <summary>A comment is mandatory for this action (400).</summary>
    CommentRequired = 1,

    /// <summary>A correction is not valid: unknown field, wrong value kind, unknown candidate, new line item (400).</summary>
    InvalidCorrection = 2,

    /// <summary>The customer to assign does not exist or is inactive (400).</summary>
    CustomerNotFound = 3,

    /// <summary>The review status does not allow the action (409).</summary>
    InvalidTransition = 4,

    /// <summary>A business rule blocks approval, for example a missing customer PO number (409).</summary>
    ApprovalBlocked = 5,

    /// <summary>The same customer PO is already approved for this customer (409).</summary>
    DuplicatePurchaseOrder = 6,

    /// <summary>Four-eyes: the user corrected the document and may not approve it (403).</summary>
    FourEyes = 7,

    /// <summary>The command needs the document's ETag in <c>If-Match</c> (428).</summary>
    PreconditionRequired = 8,
}

/// <summary>A refused review command; <see cref="Code"/> refines <see cref="Error"/> (for example the approval blocker).</summary>
public sealed class ReviewException : Exception
{
    public ReviewException(ReviewError error, string message, string? code = null, Guid? relatedDocumentId = null)
        : base(message)
    {
        Error = error;
        Code = code ?? error.ToString();
        RelatedDocumentId = relatedDocumentId;
    }

    public ReviewError Error { get; }

    public string Code { get; }

    /// <summary>For <see cref="ReviewError.DuplicatePurchaseOrder"/>: the document that is already approved.</summary>
    public Guid? RelatedDocumentId { get; }
}

/// <summary>A tracked document loaded for a review command.</summary>
public sealed record ReviewDocument(
    Guid DocumentId,
    DocumentProcessingStatus ProcessingStatus,
    DocumentReviewStatus? ReviewStatus,
    bool IsArchived,
    Guid? CustomerId,
    CustomerMatchStatus CustomerMatchStatus,
    PurchaseOrderDto? CurrentValues,
    string? ExtractionResultJson,
    uint Version = 0,
    bool IsCorrected = false);

public sealed record NewCorrection(
    Guid BatchId,
    string FieldPath,
    int? LineIndex,
    string? OriginalValueJson,
    string? PreviousValueJson,
    string? CorrectedValueJson,
    Guid? SourceCandidateId,
    string Comment);

public sealed record NewApprovedSnapshot(
    Guid Id,
    string PurchaseOrderJson,
    Guid? CustomerId,
    string CustomerKey,
    string CustomerPoNumber,
    string NormalizedCustomerPoNumber,
    string ContentHash);

/// <summary>Everything one review command changes, staged in one commit together with its audit event.</summary>
public sealed record ReviewChange(Guid DocumentId, uint ExpectedVersion, Guid? ActorUserId, DateTimeOffset OccurredAt)
{
    /// <summary><c>User</c> (default) or <c>Rule</c> (automatic action; <see cref="RuleVersionId"/> names the rule version).</summary>
    public ActorType ActorType { get; init; } = ActorType.User;

    public Guid? RuleVersionId { get; init; }

    public WorkflowAction? Action { get; init; }

    public DocumentReviewStatus? ToStatus { get; init; }

    public string? Comment { get; init; }

    /// <summary>New current values (corrections), written to the header and line tables.</summary>
    public PurchaseOrderDto? CurrentValues { get; init; }

    public IReadOnlyList<NewCorrection> Corrections { get; init; } = [];

    public NewApprovedSnapshot? Snapshot { get; init; }

    /// <summary>Phase 1H: with an approval snapshot, queue the Sales Order integration for this target (outbox, same commit).</summary>
    public string? IntegrationTarget { get; init; }

    /// <summary>Manual customer assignment.</summary>
    public Guid? AssignCustomerId { get; init; }
}

/// <summary>One recorded correction (history).</summary>
public sealed record CorrectionEntry(
    long Id,
    Guid BatchId,
    string Field,
    int? LineIndex,
    FieldValueDto? OriginalValue,
    FieldValueDto? PreviousValue,
    FieldValueDto? CorrectedValue,
    Guid? SourceCandidateId,
    string Comment,
    UserReference CorrectedBy,
    DateTimeOffset CorrectedAt);

/// <summary>One status transition (history).</summary>
public sealed record StatusTransitionEntry(
    long Id,
    WorkflowStatusKind StatusKind,
    string? FromStatus,
    string ToStatus,
    WorkflowAction Action,
    string? Comment,
    ActorType ActorType,
    UserReference? Actor,
    DateTimeOffset OccurredAt);

public sealed record AuditEventView(
    long Id,
    DateTimeOffset OccurredAt,
    ActorType ActorType,
    UserReference? Actor,
    IReadOnlyList<string> ActorRoles,
    string EventType,
    string EntityType,
    string EntityId,
    Guid? DocumentId,
    string? CorrelationId,
    JsonElement? Data);

/// <summary>Filters and paging of <c>GET /api/audit-events</c>.</summary>
public sealed record AuditEventQuery
{
    public string? EventType { get; init; }

    public string? EntityType { get; init; }

    public string? EntityId { get; init; }

    public Guid? DocumentId { get; init; }

    public Guid? ActorUserId { get; init; }

    public DateTimeOffset? From { get; init; }

    /// <summary>Exclusive.</summary>
    public DateTimeOffset? To { get; init; }

    public int Page { get; init; } = 1;

    public int PageSize { get; init; } = 50;
}
