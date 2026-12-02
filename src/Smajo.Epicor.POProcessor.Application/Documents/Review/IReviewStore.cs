using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.Application.Documents.Review;

/// <summary>Persistence of review commands (Phase 1F). <see cref="StageAsync"/> stages; the unit of work commits.</summary>
public interface IReviewStore
{
    /// <summary>Loads the document (tracked) with its current values and current extraction result.</summary>
    Task<ReviewDocument?> LoadAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>The document that holds the active approval for this business key, if any.</summary>
    Task<Guid?> FindActiveApprovalAsync(string customerKey, string normalizedCustomerPoNumber, CancellationToken cancellationToken);

    Task<bool> IsActiveCustomerAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>
    /// Stages the change: document statuses and counters (checked against <see cref="ReviewChange.ExpectedVersion"/>
    /// on commit), the status transition, corrections, current values, the approved snapshot and customer assignment.
    /// </summary>
    Task StageAsync(ReviewChange change, CancellationToken cancellationToken);
}

/// <summary>Read access to review history and audit events.</summary>
public interface IReviewHistoryQueries
{
    Task<IReadOnlyList<CorrectionEntry>> GetCorrectionsAsync(Guid documentId, CancellationToken cancellationToken);

    Task<IReadOnlyList<StatusTransitionEntry>> GetTransitionsAsync(Guid documentId, CancellationToken cancellationToken);

    Task<PagedResult<AuditEventView>> GetAuditEventsAsync(AuditEventQuery query, CancellationToken cancellationToken);
}
