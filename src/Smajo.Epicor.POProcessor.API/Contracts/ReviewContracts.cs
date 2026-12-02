using Microsoft.AspNetCore.Mvc;
using Smajo.Epicor.POProcessor.Application.Documents.Review;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;

namespace Smajo.Epicor.POProcessor.API.Contracts;

/// <summary>One field correction: <c>value</c> (null clears the field) or <c>candidateId</c> (take an extraction candidate).</summary>
public sealed record FieldCorrectionRequest(string Field, FieldValueDto? Value, Guid? CandidateId);

/// <summary>A batch of corrections with one mandatory comment; returns the document to PendingReview.</summary>
public sealed record CorrectionBatchRequest(IReadOnlyList<FieldCorrectionRequest>? Corrections, string? Comment)
{
    public IReadOnlyList<FieldCorrectionInput> ToInputs() =>
        (Corrections ?? []).Select(item => new FieldCorrectionInput(item.Field ?? string.Empty, item.Value, item.CandidateId)).ToList();
}

/// <summary>Comment of approve (optional), reject and request-correction (mandatory).</summary>
public sealed record ReviewCommentRequest(string? Comment);

/// <summary>Manual customer assignment; the comment is mandatory.</summary>
public sealed record AssignCustomerRequest(Guid CustomerId, string? Comment);

/// <summary>Query string of <c>GET /api/audit-events</c>.</summary>
public sealed class AuditEventListRequest
{
    [FromQuery(Name = "eventType")]
    public string? EventType { get; init; }

    [FromQuery(Name = "entityType")]
    public string? EntityType { get; init; }

    [FromQuery(Name = "entityId")]
    public string? EntityId { get; init; }

    [FromQuery(Name = "documentId")]
    public Guid? DocumentId { get; init; }

    [FromQuery(Name = "actorUserId")]
    public Guid? ActorUserId { get; init; }

    [FromQuery(Name = "from")]
    public DateTimeOffset? From { get; init; }

    /// <summary>Exclusive.</summary>
    [FromQuery(Name = "to")]
    public DateTimeOffset? To { get; init; }

    [FromQuery(Name = "page")]
    public int Page { get; init; } = 1;

    /// <summary>1 to 200, default 50.</summary>
    [FromQuery(Name = "pageSize")]
    public int PageSize { get; init; } = 50;

    public AuditEventQuery ToQuery() => new()
    {
        EventType = EventType,
        EntityType = EntityType,
        EntityId = EntityId,
        DocumentId = DocumentId,
        ActorUserId = ActorUserId,
        From = From,
        To = To,
        Page = Page,
        PageSize = PageSize,
    };
}
