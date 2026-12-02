using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.Workflow;

namespace Smajo.Epicor.POProcessor.API.Contracts;

/// <summary>An accepted upload. <c>duplicateOfDocumentIds</c> lists earlier byte-identical uploads.</summary>
public sealed record DocumentUploadResponse(
    Guid DocumentId,
    string FileName,
    DocumentProcessingStatus ProcessingStatus,
    string Sha256,
    long SizeBytes,
    IReadOnlyList<Guid> DuplicateOfDocumentIds)
{
    public static DocumentUploadResponse From(DocumentUploadResult result) => new(
        result.DocumentId, result.FileName, result.ProcessingStatus, result.Sha256, result.SizeBytes, result.DuplicateOfDocumentIds);
}

/// <summary>
/// Processing state. <c>reviewStatus</c> is set once processing has finished (PendingReview or NeedsCorrection).
/// <c>processingErrorCode</c> explains a failure or the reason of a pending retry.
/// </summary>
public sealed record DocumentProcessingResponse(
    Guid DocumentId,
    string FileName,
    DocumentProcessingStatus ProcessingStatus,
    string? ProcessingErrorCode,
    DocumentReviewStatus? ReviewStatus,
    DocumentIntegrationStatus IntegrationStatus,
    CustomerMatchStatus CustomerMatchStatus,
    DateTimeOffset UploadedAt,
    DateTimeOffset? ProcessedAt,
    int ProcessingAttempts)
{
    public static DocumentProcessingResponse From(DocumentProcessingState state) => new(
        state.DocumentId, state.OriginalFileName, state.ProcessingStatus, state.ProcessingErrorCode, state.ReviewStatus,
        state.IntegrationStatus, state.CustomerMatchStatus, state.UploadedAt, state.ProcessedAt, state.AttemptCount);
}
