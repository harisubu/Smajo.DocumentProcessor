using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Application.Documents.Retrieval;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.Application.Documents.Review;

/// <summary>
/// Phase 1F review commands: field corrections, request correction, approve, reject and manual customer assignment.
/// Each command checks the document version (<c>If-Match</c>), validates the transition (Phase 1A-R table), writes the
/// change, its status transition and its audit event in one commit. Corrections return the document to PendingReview;
/// corrections never approve. Approval freezes the current values in an approved snapshot whose business key
/// (customer + normalised customer PO number) is unique, so a customer PO can never be approved twice.
/// </summary>
public sealed partial class ReviewService
{
    public const int MaxCommentLength = 2000;
    public const int MaxCorrectionsPerBatch = 200;

    private static readonly JsonSerializerOptions ContractJson = PurchaseOrderExtractionJson.Options;

    private readonly IReviewStore _store;
    private readonly IDocumentQueries _queries;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly WorkflowOptions _workflow;
    private readonly Integration.IntegrationOptions _integration;
    private readonly ILogger<ReviewService> _logger;

    public ReviewService(
        IReviewStore store,
        IDocumentQueries queries,
        IAuditWriter audit,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        IOptions<WorkflowOptions> workflow,
        IOptions<Integration.IntegrationOptions> integration,
        ILogger<ReviewService> logger)
    {
        _store = store;
        _queries = queries;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _workflow = workflow.Value;
        _integration = integration.Value;
        _logger = logger;
    }

    /// <summary>
    /// Applies a batch of field corrections with one mandatory comment. Decision D12: header and party fields only; line items
    /// and releases are read-only (not edited, added or removed).
    /// </summary>
    public async Task CorrectAsync(Guid documentId, uint? expectedVersion, IReadOnlyList<FieldCorrectionInput> corrections, string? comment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(corrections);
        var version = RequireVersion(expectedVersion);
        var reason = RequireComment(comment);
        if (corrections.Count is 0 or > MaxCorrectionsPerBatch)
        {
            throw new ReviewException(ReviewError.InvalidCorrection, $"Send between 1 and {MaxCorrectionsPerBatch} corrections.");
        }

        if (corrections.Select(item => item.Field).Distinct(StringComparer.Ordinal).Count() != corrections.Count)
        {
            throw new ReviewException(ReviewError.InvalidCorrection, "Each field may be corrected only once per request.");
        }

        var document = await LoadOpenDocumentAsync(documentId, "corrected", cancellationToken);
        var extraction = ReadExtraction(document);
        var current = PurchaseOrderExtractionJson.ToPurchaseOrder(document.CurrentValues!);
        var original = extraction?.PurchaseOrder is { } originalDto ? PurchaseOrderExtractionJson.ToPurchaseOrder(originalDto) : null;
        var now = _timeProvider.GetUtcNow();
        var batchId = Guid.CreateVersion7();
        var recorded = new List<NewCorrection>();
        var audited = new List<object>();

        foreach (var input in corrections)
        {
            var field = ParseEditableField(input.Field);
            var (value, candidateId) = ResolveValue(input, field, extraction);
            var previous = PurchaseOrderFieldCatalog.GetValue(current, field);
            if (Equals(previous, value))
            {
                continue;
            }

            current = value is null ? PurchaseOrderFieldCatalog.ClearValue(current, field) : PurchaseOrderFieldCatalog.SetValue(current, field, value);
            var originalValue = original is null ? null : PurchaseOrderFieldCatalog.GetValue(original, field);
            recorded.Add(new NewCorrection(batchId, field.Value, field.LineIndex, Json(originalValue), Json(previous), Json(value), candidateId, reason));
            audited.Add(new { Field = field.Value, Previous = Dto(previous), Corrected = Dto(value), SourceCandidateId = candidateId });
        }

        if (recorded.Count == 0)
        {
            throw new ReviewException(ReviewError.InvalidCorrection, "The corrections do not change any value.");
        }

        await CommitAsync(
            new ReviewChange(documentId, version, _currentUser.UserId, now)
            {
                Action = WorkflowAction.Correct,
                ToStatus = DocumentReviewStatus.PendingReview,
                Comment = reason,
                CurrentValues = PurchaseOrderExtractionJson.ToPurchaseOrderDto(current),
                Corrections = recorded,
            },
            "Document.Corrected",
            new { BatchId = batchId, Comment = reason, FromStatus = document.ReviewStatus, Fields = audited },
            cancellationToken);
        LogCommand("Correct", recorded.Count);
    }

    /// <summary>PendingReview → NeedsCorrection; the comment says what has to be corrected.</summary>
    public async Task RequestCorrectionAsync(Guid documentId, uint? expectedVersion, string? comment, CancellationToken cancellationToken)
    {
        var version = RequireVersion(expectedVersion);
        var reason = RequireComment(comment);
        var document = await LoadOpenDocumentAsync(documentId, "sent back for correction", cancellationToken);
        if (document.ReviewStatus != DocumentReviewStatus.PendingReview)
        {
            throw InvalidTransition(document, "sent back for correction");
        }

        await CommitAsync(
            new ReviewChange(documentId, version, _currentUser.UserId, _timeProvider.GetUtcNow())
            {
                Action = WorkflowAction.RequestCorrection,
                ToStatus = DocumentReviewStatus.NeedsCorrection,
                Comment = reason,
            },
            "Document.CorrectionRequested",
            new { Comment = reason },
            cancellationToken);
        LogCommand("RequestCorrection", 0);
    }

    /// <summary>PendingReview or NeedsCorrection → Rejected (terminal); the comment is mandatory.</summary>
    public async Task RejectAsync(Guid documentId, uint? expectedVersion, string? comment, CancellationToken cancellationToken)
    {
        var version = RequireVersion(expectedVersion);
        var reason = RequireComment(comment);
        var document = await LoadOpenDocumentAsync(documentId, "rejected", cancellationToken);

        await CommitAsync(
            new ReviewChange(documentId, version, _currentUser.UserId, _timeProvider.GetUtcNow())
            {
                Action = WorkflowAction.Reject,
                ToStatus = DocumentReviewStatus.Rejected,
                Comment = reason,
            },
            "Document.Rejected",
            new { Comment = reason, FromStatus = document.ReviewStatus },
            cancellationToken);
        LogCommand("Reject", 0);
    }

    /// <summary>
    /// PendingReview → Approved (terminal). Blocked when the customer PO number is missing or ambiguous (D4), by
    /// four-eyes (D3) and when the same customer PO is already approved. Freezes the approved snapshot.
    /// </summary>
    public async Task ApproveAsync(Guid documentId, uint? expectedVersion, string? comment, CancellationToken cancellationToken)
    {
        var version = RequireVersion(expectedVersion);
        var note = OptionalComment(comment);
        var document = await LoadOpenDocumentAsync(documentId, "approved", cancellationToken);
        if (document.ReviewStatus != DocumentReviewStatus.PendingReview)
        {
            throw InvalidTransition(document, "approved");
        }

        var current = document.CurrentValues!;
        var poNumber = current.Header.PurchaseOrderNumber;
        var normalized = CustomerPoNumber.Normalize(poNumber);
        if (string.IsNullOrWhiteSpace(poNumber) || string.IsNullOrEmpty(normalized))
        {
            var ambiguous = ReadExtraction(document)?.FieldStates?.Any(state =>
                state.Field == PurchaseOrderFields.PurchaseOrderNumber.Value && state.State == FieldExtractionState.Ambiguous) == true;
            throw new ReviewException(
                ReviewError.ApprovalBlocked,
                ambiguous ? "Several customer PO numbers were found; correct the PO number before approving." : "The customer PO number is missing; correct it before approving.",
                ambiguous ? DocumentActionPolicy.CustomerPoNumberAmbiguous : DocumentActionPolicy.CustomerPoNumberMissing);
        }

        if (_workflow.RequireFourEyesApproval && await _queries.HasCorrectedAsync(documentId, _currentUser.UserId, cancellationToken))
        {
            throw new ReviewException(ReviewError.FourEyes, "You corrected this document; another user must approve it.", DocumentActionPolicy.FourEyes);
        }

        var customerKey = CustomerKey(document, current);
        if (await _store.FindActiveApprovalAsync(customerKey, normalized, cancellationToken) is { } existing)
        {
            throw new ReviewException(
                ReviewError.DuplicatePurchaseOrder,
                "This customer PO number is already approved for the same customer.",
                relatedDocumentId: existing);
        }

        var snapshot = CreateSnapshot(document, current);

        await CommitAsync(
            new ReviewChange(documentId, version, _currentUser.UserId, _timeProvider.GetUtcNow())
            {
                Action = WorkflowAction.Approve,
                ToStatus = DocumentReviewStatus.Approved,
                Comment = note,
                Snapshot = snapshot,
                IntegrationTarget = _integration.Enabled ? _integration.Target : null,
            },
            "Document.Approved",
            new { Comment = note, SnapshotId = snapshot.Id, snapshot.CustomerKey, snapshot.CustomerPoNumber, snapshot.ContentHash },
            cancellationToken);
        LogCommand("Approve", 0);
    }

    /// <summary>Assigns the customer manually (comment mandatory) while the document is under review.</summary>
    public async Task AssignCustomerAsync(Guid documentId, uint? expectedVersion, Guid customerId, string? comment, CancellationToken cancellationToken)
    {
        var version = RequireVersion(expectedVersion);
        var reason = RequireComment(comment);
        var document = await LoadOpenDocumentAsync(documentId, "assigned to a customer", cancellationToken);
        if (!await _store.IsActiveCustomerAsync(customerId, cancellationToken))
        {
            throw new ReviewException(ReviewError.CustomerNotFound, "The customer does not exist or is inactive.");
        }

        await CommitAsync(
            new ReviewChange(documentId, version, _currentUser.UserId, _timeProvider.GetUtcNow()) { AssignCustomerId = customerId, Comment = reason },
            "Document.CustomerAssigned",
            new { Comment = reason, PreviousCustomerId = document.CustomerId, PreviousMatchStatus = document.CustomerMatchStatus, CustomerId = customerId },
            cancellationToken);
        LogCommand("AssignCustomer", 0);
    }

    /// <summary>
    /// <c>customer:{id}</c> when a customer is assigned; otherwise <c>unmapped:</c> plus the normalised buyer name, or
    /// the document id when there is no buyer name (then no cross-document duplicate check is possible).
    /// </summary>
    public static string CustomerKey(ReviewDocument document, PurchaseOrderDto current)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(current);
        if (document.CustomerId is { } customerId)
        {
            return $"customer:{customerId:D}";
        }

        return CustomerMatcher.Normalize(current.Header.Buyer?.Name, CustomerMatchType.NormalizedText) is { Length: > 0 } buyer
            ? $"unmapped:{buyer}"
            : $"unmapped:document:{document.DocumentId:D}";
    }

    /// <summary>The frozen approved values with business key and SHA-256 (user and rule approvals alike).</summary>
    /// <exception cref="InvalidOperationException">The customer PO number is missing (checked by the caller first).</exception>
    public static NewApprovedSnapshot CreateSnapshot(ReviewDocument document, PurchaseOrderDto current)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(current);
        var poNumber = current.Header.PurchaseOrderNumber?.Trim();
        var normalized = CustomerPoNumber.Normalize(poNumber);
        if (string.IsNullOrEmpty(poNumber) || string.IsNullOrEmpty(normalized))
        {
            throw new InvalidOperationException("An approved snapshot needs a customer PO number.");
        }

        var json = JsonSerializer.Serialize(current, ContractJson);
        return new NewApprovedSnapshot(
            Guid.CreateVersion7(), json, document.CustomerId, CustomerKey(document, current), poNumber, normalized,
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))));
    }

    private async Task CommitAsync(ReviewChange change, string eventType, object data, CancellationToken cancellationToken)
    {
        await _store.StageAsync(change, cancellationToken);
        _audit.Add(new AuditEntry(
            eventType, "Document", change.DocumentId.ToString(), AuditActor.ForUser(_currentUser.UserId, _currentUser.Roles),
            change.OccurredAt, _currentUser.CorrelationId, data, change.DocumentId));

        // One SaveChanges = one database transaction (no explicit transaction, so the retrying execution strategy
        // applies unchanged, R11). The document update is checked against the expected xmin.
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task<ReviewDocument> LoadOpenDocumentAsync(Guid documentId, string action, CancellationToken cancellationToken)
    {
        var document = await _store.LoadAsync(documentId, cancellationToken) ?? throw new NotFoundException("The document does not exist.");
        if (document.IsArchived || document.ProcessingStatus != DocumentProcessingStatus.Processed || document.CurrentValues is null
            || document.ReviewStatus is not (DocumentReviewStatus.PendingReview or DocumentReviewStatus.NeedsCorrection))
        {
            throw InvalidTransition(document, action);
        }

        return document;
    }

    private static ReviewException InvalidTransition(ReviewDocument document, string action) =>
        new(ReviewError.InvalidTransition, document.ReviewStatus is { } status
            ? $"A document in status {status} cannot be {action}."
            : $"The document cannot be {action} before processing has finished.");

    private static FieldPath ParseEditableField(string path)
    {
        if (!FieldPath.TryParse(path, out var field))
        {
            throw new ReviewException(ReviewError.InvalidCorrection, $"'{path}' is not a known purchase-order field.");
        }

        // Decision D12 (confirmed 2026-11-27): line items and releases are read-only; they cannot be edited, added or
        // removed. A PO with wrong line values is rejected.
        if (!PurchaseOrderFieldViews.IsEditable(field))
        {
            throw new ReviewException(ReviewError.InvalidCorrection, $"'{path}': line items are read-only and cannot be corrected.", "LineItemsReadOnly");
        }

        return field;
    }

    private static (FieldValue? Value, Guid? CandidateId) ResolveValue(FieldCorrectionInput input, FieldPath field, PurchaseOrderExtractionResultDto? extraction)
    {
        if (input.CandidateId is { } candidateId)
        {
            if (input.Value is not null)
            {
                throw new ReviewException(ReviewError.InvalidCorrection, $"'{field}': send either a value or a candidate id, not both.");
            }

            var candidate = extraction?.Candidates.FirstOrDefault(item => item.Id == candidateId && item.Field == field.Value)
                ?? throw new ReviewException(ReviewError.InvalidCorrection, $"'{field}': the candidate does not belong to this field.");
            return (ToValue(candidate.Value, field), candidateId);
        }

        return (input.Value is null ? null : ToValue(input.Value, field), null);
    }

    private static FieldValue ToValue(FieldValueDto dto, FieldPath field)
    {
        if (dto.Kind != field.Kind)
        {
            throw new ReviewException(ReviewError.InvalidCorrection, $"'{field}' holds {field.Kind} values, not {dto.Kind}.");
        }

        try
        {
            return PurchaseOrderExtractionJson.ToFieldValue(dto);
        }
        catch (Exception exception) when (exception is JsonException or DomainException or ArgumentException or FormatException)
        {
            throw new ReviewException(ReviewError.InvalidCorrection, $"'{field}': {exception.Message}");
        }
    }

    private static PurchaseOrderExtractionResultDto? ReadExtraction(ReviewDocument document) =>
        document.ExtractionResultJson is null ? null : JsonSerializer.Deserialize<PurchaseOrderExtractionResultDto>(document.ExtractionResultJson, ContractJson);

    private static uint RequireVersion(uint? expectedVersion) =>
        expectedVersion ?? throw new ReviewException(ReviewError.PreconditionRequired, "Send the document's ETag in the If-Match header.");

    private static string RequireComment(string? comment) =>
        OptionalComment(comment) ?? throw new ReviewException(ReviewError.CommentRequired, "A comment is required.");

    private static string? OptionalComment(string? comment)
    {
        var trimmed = comment?.Trim();
        if (trimmed is { Length: > MaxCommentLength })
        {
            throw new ReviewException(ReviewError.CommentRequired, $"The comment must not exceed {MaxCommentLength} characters.");
        }

        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static FieldValueDto? Dto(FieldValue? value) => value is null ? null : PurchaseOrderExtractionJson.ToFieldValueDto(value);

    private static string? Json(FieldValue? value) => value is null ? null : JsonSerializer.Serialize(Dto(value), ContractJson);

    [LoggerMessage(Level = LogLevel.Information, Message = "Review command {Command} committed. Corrected fields: {FieldCount}")]
    private partial void LogCommand(string command, int fieldCount);
}

/// <summary>Read access to correction history, status transitions and audit events (Phase 1F).</summary>
public sealed class ReviewHistoryService
{
    public const int MaxAuditPageSize = 200;

    private readonly IReviewHistoryQueries _history;
    private readonly IDocumentQueries _documents;

    public ReviewHistoryService(IReviewHistoryQueries history, IDocumentQueries documents)
    {
        _history = history;
        _documents = documents;
    }

    public async Task<IReadOnlyList<CorrectionEntry>> GetCorrectionsAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await EnsureExistsAsync(documentId, cancellationToken);
        return await _history.GetCorrectionsAsync(documentId, cancellationToken);
    }

    public async Task<IReadOnlyList<StatusTransitionEntry>> GetTransitionsAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await EnsureExistsAsync(documentId, cancellationToken);
        return await _history.GetTransitionsAsync(documentId, cancellationToken);
    }

    public Task<PagedResult<AuditEventView>> GetAuditEventsAsync(AuditEventQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 1 || query.PageSize is < 1 or > MaxAuditPageSize)
        {
            throw new InvalidRequestException($"page must be 1 or greater and pageSize between 1 and {MaxAuditPageSize}.");
        }

        return _history.GetAuditEventsAsync(query, cancellationToken);
    }

    private async Task EnsureExistsAsync(Guid documentId, CancellationToken cancellationToken) =>
        _ = await _documents.GetDocumentAsync(documentId, cancellationToken) ?? throw new NotFoundException("The document does not exist.");
}
