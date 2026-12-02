using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;

namespace Smajo.Epicor.POProcessor.Application.Documents.Retrieval;

/// <summary>Read-only document queries (Phase 1E). All reads are untracked.</summary>
public interface IDocumentQueries
{
    Task<PagedResult<DocumentListItem>> SearchAsync(DocumentSearchQuery query, CancellationToken cancellationToken);

    Task<DocumentRecord?> GetDocumentAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>Whether <paramref name="userId"/> made any correction on the document (four-eyes rule).</summary>
    Task<bool> HasCorrectedAsync(Guid documentId, Guid userId, CancellationToken cancellationToken);

    /// <summary>The current extraction run with its text-extraction file, or null when the document has none.</summary>
    Task<StoredExtraction?> GetCurrentExtractionAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>The current values, or null when the document has not been processed.</summary>
    Task<CurrentPurchaseOrderRecord?> GetCurrentPurchaseOrderAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>The latest correction of each corrected field.</summary>
    Task<IReadOnlyList<CorrectionRecord>> GetLatestCorrectionsAsync(Guid documentId, CancellationToken cancellationToken);
}

/// <summary>A document row with its denormalised header summary and stored-file information.</summary>
public sealed record DocumentRecord(
    DocumentListItem Summary,
    string? ProcessingErrorCode,
    double? MeanOcrConfidence,
    UserReference? UploadedBy,
    UserReference? ApprovedBy,
    DateTimeOffset? ApprovedAt,
    UserReference? RejectedBy,
    DateTimeOffset? RejectedAt,
    DocumentFileInfo? OriginalFile,
    string? OriginalStorageKey,
    ExtractionSummary? CurrentExtraction,
    uint Version);

public sealed record StoredExtraction(
    ExtractionSummary Summary,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    string ResultJson,
    string? EngineInfoJson,
    string? TextStorageKey);

public sealed record CurrentPurchaseOrderRecord(Guid BaselineExtractionId, DateTimeOffset UpdatedAt, PurchaseOrderDto PurchaseOrder);

public sealed record CorrectionRecord(string FieldPath, Guid CorrectedBy, DateTimeOffset CorrectedAt, string Comment, Guid? SourceCandidateId);
