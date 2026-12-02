using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Application.Documents.Retrieval;
using Smajo.Epicor.POProcessor.Application.Documents.Review;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Workflow;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence.Entities;

namespace Smajo.Epicor.POProcessor.Infrastructure.Persistence.Stores;

/// <summary>EF Core implementation of <see cref="IReviewStore"/>.</summary>
internal sealed class EfReviewStore : IReviewStore
{
    private readonly POProcessorDbContext _context;

    public EfReviewStore(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task<ReviewDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var document = await _context.Documents.FirstOrDefaultAsync(item => item.Id == documentId, cancellationToken);
        if (document is null)
        {
            return null;
        }

        var header = await _context.PurchaseOrderHeaders.FirstOrDefaultAsync(item => item.DocumentId == documentId, cancellationToken);
        PurchaseOrderDto? current = null;
        if (header is not null)
        {
            var lines = await _context.PurchaseOrderLines.Where(line => line.DocumentId == documentId).OrderBy(line => line.LineIndex).ToListAsync(cancellationToken);
            current = CurrentValuesProjection.ToDto(header, lines);
        }

        var extraction = document.CurrentExtractionId is { } extractionId
            ? await _context.ExtractionResults.AsNoTracking().Where(result => result.Id == extractionId).Select(result => result.Result).FirstOrDefaultAsync(cancellationToken)
            : null;

        return new ReviewDocument(
            document.Id, document.ProcessingStatus, document.ReviewStatus, document.ArchivedAt is not null, document.CustomerId,
            document.CustomerMatchStatus, current, extraction, document.Version, document.IsCorrected);
    }

    public Task<Guid?> FindActiveApprovalAsync(string customerKey, string normalizedCustomerPoNumber, CancellationToken cancellationToken) =>
        _context.ApprovedSnapshots.AsNoTracking()
            .Where(snapshot => snapshot.IsActive && snapshot.CustomerKey == customerKey && snapshot.NormalizedCustomerPoNumber == normalizedCustomerPoNumber)
            .Select(snapshot => (Guid?)snapshot.DocumentId)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<bool> IsActiveCustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        _context.Customers.AsNoTracking().AnyAsync(customer => customer.Id == customerId && customer.IsActive, cancellationToken);

    public async Task StageAsync(ReviewChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);

        // Tracked by LoadAsync; the expected version turns the UPDATE into "… WHERE xmin = expected" (412 otherwise).
        var document = await _context.Documents.FirstAsync(item => item.Id == change.DocumentId, cancellationToken);
        _context.Entry(document).Property(item => item.Version).OriginalValue = change.ExpectedVersion;

        if (change.ToStatus is { } toStatus)
        {
            _context.StatusTransitions.Add(new DocumentStatusTransitionEntity
            {
                DocumentId = document.Id,
                StatusKind = WorkflowStatusKind.Review,
                FromStatus = document.ReviewStatus?.ToString(),
                ToStatus = toStatus.ToString(),
                Action = change.Action ?? throw new InvalidOperationException("A status change needs an action."),
                Comment = change.Comment,
                ActorType = change.ActorType,
                ActorUserId = change.ActorUserId,
                RuleVersionId = change.RuleVersionId,
                OccurredAt = change.OccurredAt,
            });
            document.ReviewStatus = toStatus;
            document.StatusChangedAt = change.OccurredAt;
        }

        if (change.Action is WorkflowAction.Approve or WorkflowAction.AutoApprove)
        {
            document.ApprovedAt = change.OccurredAt;
            document.ApprovedBy = change.ActorUserId;
        }
        else if (change.Action is WorkflowAction.Reject or WorkflowAction.AutoReject)
        {
            document.RejectedAt = change.OccurredAt;
            document.RejectedBy = change.ActorUserId;
        }

        if (change.Corrections.Count > 0)
        {
            document.IsCorrected = true;
            document.CorrectionCount += change.Corrections.Count;
            _context.Corrections.AddRange(change.Corrections.Select(correction => new PurchaseOrderCorrectionEntity
            {
                DocumentId = document.Id,
                CorrectionBatchId = correction.BatchId,
                FieldPath = correction.FieldPath,
                LineIndex = correction.LineIndex,
                OriginalValue = correction.OriginalValueJson,
                PreviousValue = correction.PreviousValueJson,
                CorrectedValue = correction.CorrectedValueJson,
                SourceCandidateId = correction.SourceCandidateId,
                Comment = correction.Comment,
                CorrectedBy = change.ActorUserId ?? throw new InvalidOperationException("Corrections are made by users."),
                CorrectedAt = change.OccurredAt,
            }));
        }

        if (change.CurrentValues is { } values)
        {
            await StageCurrentValuesAsync(document.Id, values, change.OccurredAt, cancellationToken);
        }

        if (change.Snapshot is { } snapshot)
        {
            _context.ApprovedSnapshots.Add(new ApprovedSnapshotEntity
            {
                Id = snapshot.Id,
                DocumentId = document.Id,
                PurchaseOrder = snapshot.PurchaseOrderJson,
                CustomerId = snapshot.CustomerId,
                CustomerKey = snapshot.CustomerKey,
                CustomerPoNumber = snapshot.CustomerPoNumber,
                NormalizedCustomerPoNumber = snapshot.NormalizedCustomerPoNumber,
                ContentHash = snapshot.ContentHash,
                ApprovedBy = change.ActorUserId,
                ApprovedByRuleVersionId = change.RuleVersionId,
                ApprovedAt = change.OccurredAt,
                IsActive = true,
            });
        }

        // Phase 1H transactional outbox: the approval commit also queues the Sales Order integration.
        if (change.Snapshot is { } approved && change.IntegrationTarget is { } target)
        {
            _context.IntegrationJobs.Add(new IntegrationJobEntity
            {
                DocumentId = document.Id,
                SnapshotId = approved.Id,
                TargetKind = target,
                IdempotencyKey = $"{document.Id:N}:{approved.ContentHash}",
                Status = IntegrationJobStatus.Pending,
                AvailableAt = change.OccurredAt,
                CreatedAt = change.OccurredAt,
            });
            _context.StatusTransitions.Add(new DocumentStatusTransitionEntity
            {
                DocumentId = document.Id,
                StatusKind = WorkflowStatusKind.Integration,
                FromStatus = document.IntegrationStatus.ToString(),
                ToStatus = nameof(DocumentIntegrationStatus.IntegrationPending),
                Action = WorkflowAction.IntegrationRequested,
                ActorType = change.ActorType,
                ActorUserId = change.ActorUserId,
                RuleVersionId = change.RuleVersionId,
                OccurredAt = change.OccurredAt,
            });
            document.IntegrationStatus = DocumentIntegrationStatus.IntegrationPending;
        }

        if (change.AssignCustomerId is { } customerId)
        {
            document.CustomerId = customerId;
            document.CustomerMatchStatus = CustomerMatchStatus.ManuallyAssigned;
        }
    }

    /// <summary>Overwrites the current header and line values (same line set; D12: no lines added or removed).</summary>
    private async Task StageCurrentValuesAsync(Guid documentId, PurchaseOrderDto values, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var header = await _context.PurchaseOrderHeaders.FirstAsync(item => item.DocumentId == documentId, cancellationToken);
        _context.Entry(header).CurrentValues.SetValues(PurchaseOrderProjection.ToHeader(documentId, header.BaselineExtractionId, values.Header, now));

        var lines = await _context.PurchaseOrderLines.Where(line => line.DocumentId == documentId).ToDictionaryAsync(line => line.LineIndex, cancellationToken);
        if (lines.Count != values.LineItems.Count)
        {
            throw new InvalidOperationException("Corrections must not change the number of line items.");
        }

        foreach (var (line, index) in values.LineItems.Select((line, index) => (line, index)))
        {
            var entity = lines[index];
            var updated = PurchaseOrderProjection.ToLine(documentId, index, line, now);
            updated.Id = entity.Id;
            _context.Entry(entity).CurrentValues.SetValues(updated);
        }
    }
}

/// <summary>EF Core implementation of <see cref="IReviewHistoryQueries"/> (untracked).</summary>
internal sealed class EfReviewHistoryQueries : IReviewHistoryQueries
{
    private static readonly JsonSerializerOptions ContractJson = PurchaseOrderExtractionJson.Options;

    private readonly POProcessorDbContext _context;

    public EfReviewHistoryQueries(POProcessorDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<CorrectionEntry>> GetCorrectionsAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var rows = await _context.Corrections.AsNoTracking()
            .Where(correction => correction.DocumentId == documentId)
            .OrderBy(correction => correction.CorrectedAt).ThenBy(correction => correction.Id)
            .ToListAsync(cancellationToken);
        var names = await NamesAsync(rows.Select(row => (Guid?)row.CorrectedBy), cancellationToken);
        return rows.Select(row => new CorrectionEntry(
            row.Id, row.CorrectionBatchId, row.FieldPath, row.LineIndex, Value(row.OriginalValue), Value(row.PreviousValue), Value(row.CorrectedValue),
            row.SourceCandidateId, row.Comment, new UserReference(row.CorrectedBy, names.GetValueOrDefault(row.CorrectedBy)), row.CorrectedAt)).ToList();
    }

    public async Task<IReadOnlyList<StatusTransitionEntry>> GetTransitionsAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var rows = await _context.StatusTransitions.AsNoTracking()
            .Where(transition => transition.DocumentId == documentId)
            .OrderBy(transition => transition.OccurredAt).ThenBy(transition => transition.Id)
            .ToListAsync(cancellationToken);
        var names = await NamesAsync(rows.Select(row => row.ActorUserId), cancellationToken);
        return rows.Select(row => new StatusTransitionEntry(
            row.Id, row.StatusKind, row.FromStatus, row.ToStatus, row.Action, row.Comment, row.ActorType,
            row.ActorUserId is { } id ? new UserReference(id, names.GetValueOrDefault(id)) : null, row.OccurredAt)).ToList();
    }

    public async Task<PagedResult<AuditEventView>> GetAuditEventsAsync(AuditEventQuery query, CancellationToken cancellationToken)
    {
        var events = _context.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query.EventType))
        {
            events = events.Where(item => item.EventType == query.EventType);
        }

        if (!string.IsNullOrWhiteSpace(query.EntityType))
        {
            events = events.Where(item => item.EntityType == query.EntityType);
        }

        if (!string.IsNullOrWhiteSpace(query.EntityId))
        {
            events = events.Where(item => item.EntityId == query.EntityId);
        }

        if (query.DocumentId is { } documentId)
        {
            events = events.Where(item => item.DocumentId == documentId);
        }

        if (query.ActorUserId is { } actor)
        {
            events = events.Where(item => item.ActorUserId == actor);
        }

        if (query.From is { } from)
        {
            events = events.Where(item => item.OccurredAt >= from);
        }

        if (query.To is { } to)
        {
            events = events.Where(item => item.OccurredAt < to);
        }

        var total = await events.CountAsync(cancellationToken);
        var rows = await events.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .ToListAsync(cancellationToken);
        var names = await NamesAsync(rows.Select(row => row.ActorUserId), cancellationToken);
        var items = rows.Select(row => new AuditEventView(
            row.Id, row.OccurredAt, row.ActorType, row.ActorUserId is { } id ? new UserReference(id, names.GetValueOrDefault(id)) : null,
            row.ActorRoles, row.EventType, row.EntityType, row.EntityId, row.DocumentId, row.CorrelationId,
            row.Data is null ? null : JsonDocument.Parse(row.Data).RootElement.Clone())).ToList();
        return new PagedResult<AuditEventView>(items, query.Page, query.PageSize, total);
    }

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        var distinct = ids.Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        return distinct.Count == 0
            ? []
            : await _context.Users.AsNoTracking().Where(user => distinct.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
    }

    private static FieldValueDto? Value(string? json) => json is null ? null : JsonSerializer.Deserialize<FieldValueDto>(json, ContractJson);
}
