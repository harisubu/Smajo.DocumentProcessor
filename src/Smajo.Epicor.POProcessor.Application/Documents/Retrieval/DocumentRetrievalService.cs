using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Documents.Processing;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Application.Identity;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.Documents.Retrieval;

/// <summary>
/// Phase 1E: read access to stored documents for the review UI: list/search, detail with allowed actions, the original
/// PDF, pages and text of the stored text extraction, the original extraction and the current purchase order with
/// per-field review information and candidates. Read-only: nothing is written or audited here.
/// </summary>
public sealed class DocumentRetrievalService
{
    private const string NotFoundMessage = "The document does not exist.";
    private const string NotProcessedMessage = "The document has not been processed yet.";

    private readonly IDocumentQueries _queries;
    private readonly IDocumentFileStore _files;
    private readonly ICurrentUser _currentUser;
    private readonly WorkflowOptions _workflow;

    public DocumentRetrievalService(IDocumentQueries queries, IDocumentFileStore files, ICurrentUser currentUser, IOptions<WorkflowOptions> workflow)
    {
        _queries = queries;
        _files = files;
        _currentUser = currentUser;
        _workflow = workflow.Value;
    }

    public static string ETag(uint version) => string.Create(CultureInfo.InvariantCulture, $"\"{version}\"");

    public Task<PagedResult<DocumentListItem>> SearchAsync(DocumentSearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 1)
        {
            throw new InvalidRequestException("page must be 1 or greater.");
        }

        if (query.PageSize is < 1 or > DocumentSearchQuery.MaxPageSize)
        {
            throw new InvalidRequestException($"pageSize must be between 1 and {DocumentSearchQuery.MaxPageSize}.");
        }

        if (query.Search is { Length: > DocumentSearchQuery.MaxSearchLength })
        {
            throw new InvalidRequestException($"search must not exceed {DocumentSearchQuery.MaxSearchLength} characters.");
        }

        if (query.OcrConfidenceBelow is < 0 or > 1)
        {
            throw new InvalidRequestException("ocrConfidenceBelow must be between 0 and 1.");
        }

        return _queries.SearchAsync(query with { Search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim() }, cancellationToken);
    }

    public async Task<DocumentDetail> GetDetailAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var record = await _queries.GetDocumentAsync(documentId, cancellationToken) ?? throw new NotFoundException(NotFoundMessage);
        var summary = record.Summary;

        var hasPoNumber = !string.IsNullOrWhiteSpace(summary.PurchaseOrderNumber);
        var ambiguous = false;
        if (!hasPoNumber && record.CurrentExtraction is not null && await _queries.GetCurrentExtractionAsync(documentId, cancellationToken) is { } extraction)
        {
            ambiguous = ReadResult(extraction).FieldStates?.Any(state =>
                state.Field == PurchaseOrderFields.PurchaseOrderNumber.Value && state.State == FieldExtractionState.Ambiguous) == true;
        }

        var permissions = Permissions.ForRoles(_currentUser.Roles);
        var userHasCorrected = summary.CorrectionCount > 0 && _currentUser.IsAuthenticated
            && await _queries.HasCorrectedAsync(documentId, _currentUser.UserId, cancellationToken);
        var (allowed, blockers) = DocumentActionPolicy.Evaluate(
            new DocumentActionContext(summary.ProcessingStatus, summary.ReviewStatus, summary.IsArchived, hasPoNumber, ambiguous, userHasCorrected, permissions.ToHashSet(StringComparer.Ordinal)),
            _workflow);

        return new DocumentDetail(
            summary.DocumentId, summary.FileName, summary.ProcessingStatus, record.ProcessingErrorCode, summary.ReviewStatus,
            summary.IntegrationStatus, summary.CustomerMatchStatus, summary.CustomerId, summary.CustomerName,
            summary.PurchaseOrderNumber, summary.OrderDate, summary.BuyerName, summary.SupplierName, summary.Currency,
            summary.GrandTotalAmount, summary.GrandTotalCurrency, summary.LineCount, summary.IsCorrected, summary.CorrectionCount,
            summary.MinOcrConfidence, record.MeanOcrConfidence, record.UploadedBy, summary.UploadedAt, summary.ProcessedAt,
            summary.StatusChangedAt, record.ApprovedBy, record.ApprovedAt, record.RejectedBy, record.RejectedAt, summary.IsArchived,
            record.OriginalFile, record.CurrentExtraction, allowed, blockers, ETag(record.Version));
    }

    public async Task<DocumentFileContent> OpenOriginalPdfAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var record = await _queries.GetDocumentAsync(documentId, cancellationToken) ?? throw new NotFoundException(NotFoundMessage);
        if (record.OriginalFile is not { } file || record.OriginalStorageKey is not { } key)
        {
            throw new NotFoundException("The document has no stored PDF.");
        }

        var stream = await _files.OpenReadAsync(key, cancellationToken);
        return new DocumentFileContent(stream, record.Summary.FileName, file.ContentType, file.SizeBytes, file.Sha256);
    }

    public async Task<DocumentPages> GetPagesAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var (extraction, text) = await LoadTextAsync(documentId, cancellationToken);
        return new DocumentPages(
            documentId,
            extraction.Summary.ExtractionId,
            text.PageCount,
            text.ExtractionMethod,
            text.Classification.ContentType,
            text.Pages.Select(page => new PageSummary(
                page.PageNumber, page.Width, page.Height, page.Rotation, page.ExtractionMethod, page.WordCount,
                page.Classification.ContentType, page.Ocr.Status, page.Ocr.MeanConfidence)).ToList());
    }

    /// <summary>The stored text extraction, limited to <paramref name="pageNumbers"/> when given (large documents).</summary>
    public async Task<DocumentText> GetTextAsync(Guid documentId, IReadOnlyCollection<int>? pageNumbers, CancellationToken cancellationToken)
    {
        var (extraction, text) = await LoadTextAsync(documentId, cancellationToken);
        if (pageNumbers is { Count: > 0 })
        {
            var invalid = pageNumbers.Where(page => page < 1 || page > text.PageCount).ToList();
            if (invalid.Count > 0)
            {
                throw new InvalidRequestException(string.Create(CultureInfo.InvariantCulture, $"page must be between 1 and {text.PageCount}."));
            }

            var selected = pageNumbers.ToHashSet();
            text = text with { Pages = text.Pages.Where(page => selected.Contains(page.PageNumber)).ToList() };
        }

        return new DocumentText(documentId, extraction.Summary.ExtractionId, text);
    }

    public async Task<DocumentExtraction> GetExtractionAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var extraction = await LoadExtractionAsync(documentId, cancellationToken);
        var summary = extraction.Summary;
        JsonElement? engineInfo = extraction.EngineInfoJson is null ? null : JsonDocument.Parse(extraction.EngineInfoJson).RootElement.Clone();
        return new DocumentExtraction(
            summary.ExtractionId, documentId, summary.Sequence, summary.Status, summary.ValidationOutcome, summary.WarningCount,
            extraction.StartedAt, extraction.FinishedAt, summary.CreatedAt, engineInfo, ReadResult(extraction));
    }

    public async Task<CurrentPurchaseOrder> GetPurchaseOrderAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var record = await _queries.GetDocumentAsync(documentId, cancellationToken) ?? throw new NotFoundException(NotFoundMessage);
        var current = await _queries.GetCurrentPurchaseOrderAsync(documentId, cancellationToken) ?? throw new NotFoundException(NotProcessedMessage);
        var extraction = await LoadExtractionAsync(documentId, cancellationToken);
        var corrections = await _queries.GetLatestCorrectionsAsync(documentId, cancellationToken);

        var result = ReadResult(extraction);
        var fields = PurchaseOrderFieldViews.Build(current.PurchaseOrder, result, corrections);
        return new CurrentPurchaseOrder(
            documentId, current.BaselineExtractionId, record.Summary.IsCorrected, current.UpdatedAt, current.PurchaseOrder, fields,
            result.LineItemRows, ETag(record.Version));
    }

    public async Task<FieldCandidates> GetCandidatesAsync(Guid documentId, string fieldPath, CancellationToken cancellationToken)
    {
        if (!FieldPath.TryParse(fieldPath, out var field))
        {
            throw new InvalidRequestException($"'{fieldPath}' is not a known purchase-order field.");
        }

        var extraction = await LoadExtractionAsync(documentId, cancellationToken);
        var result = ReadResult(extraction);
        var resolution = result.Resolutions.FirstOrDefault(item => item.Field == field.Value);
        var decisions = (resolution?.Decisions ?? []).ToDictionary(decision => decision.CandidateId);
        var state = result.FieldStates?.FirstOrDefault(item => item.Field == field.Value)?.State;

        var candidates = result.Candidates
            .Where(candidate => candidate.Field == field.Value)
            .Select(candidate =>
            {
                var decision = decisions.GetValueOrDefault(candidate.Id);
                return new CandidateView(
                    candidate.Id, candidate.Value, candidate.RawText, candidate.StrategyId, candidate.ExtractionConfidence,
                    PurchaseOrderFieldViews.OcrConfidence(candidate), decision?.Status, decision?.Reason,
                    candidate.Id == resolution?.SelectedCandidateId, candidate.Evidence);
            })
            .ToList();

        return new FieldCandidates(
            documentId, extraction.Summary.ExtractionId, field.Value, state, resolution?.Outcome, resolution?.Explanation,
            resolution?.SelectedCandidateId, candidates);
    }

    private async Task<StoredExtraction> LoadExtractionAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var extraction = await _queries.GetCurrentExtractionAsync(documentId, cancellationToken);
        if (extraction is not null)
        {
            return extraction;
        }

        _ = await _queries.GetDocumentAsync(documentId, cancellationToken) ?? throw new NotFoundException(NotFoundMessage);
        throw new NotFoundException(NotProcessedMessage);
    }

    private async Task<(StoredExtraction Extraction, Serialization.ExtractTextResponse Text)> LoadTextAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var extraction = await LoadExtractionAsync(documentId, cancellationToken);
        if (extraction.TextStorageKey is not { } key)
        {
            throw new NotFoundException("The document has no stored text extraction.");
        }

        await using var stream = await _files.OpenReadAsync(key, cancellationToken);
        var text = await DocumentStorageConventions.ReadTextExtractionAsync(stream, cancellationToken)
            ?? throw new InvalidOperationException("The stored text extraction is empty.");
        return (extraction, text);
    }

    private static PurchaseOrderExtractionResultDto ReadResult(StoredExtraction extraction) =>
        JsonSerializer.Deserialize<PurchaseOrderExtractionResultDto>(extraction.ResultJson, PurchaseOrderExtractionJson.Options)
        ?? throw new InvalidOperationException("The stored extraction result is empty.");
}

/// <summary>Builds the per-field review view of the current purchase order.</summary>
public static class PurchaseOrderFieldViews
{
    private const string LinePrefix = "lineItems.";
    private const string ReleasePrefix = "lineItems.releases.";

    /// <summary>
    /// Every header and party field, and every field of each current or original line item and release, with current
    /// value, original value, value source, extraction state, OCR confidence and the selected candidate's evidence.
    /// </summary>
    public static IReadOnlyList<FieldView> Build(
        PurchaseOrderDto current,
        PurchaseOrderExtractionResultDto extraction,
        IReadOnlyList<CorrectionRecord> corrections)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(extraction);
        ArgumentNullException.ThrowIfNull(corrections);

        var currentOrder = PurchaseOrderExtractionJson.ToPurchaseOrder(current);
        var originalOrder = extraction.PurchaseOrder is null ? null : PurchaseOrderExtractionJson.ToPurchaseOrder(extraction.PurchaseOrder);
        var candidatesByField = extraction.Candidates.ToLookup(candidate => candidate.Field, StringComparer.Ordinal);
        var candidatesById = extraction.Candidates.ToDictionary(candidate => candidate.Id);
        var resolutions = extraction.Resolutions.GroupBy(item => item.Field, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var states = (extraction.FieldStates ?? []).GroupBy(item => item.Field, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
        var correctionsByField = corrections.GroupBy(item => item.FieldPath, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.MaxBy(item => item.CorrectedAt)!, StringComparer.Ordinal);

        var originalLines = extraction.PurchaseOrder?.LineItems ?? [];
        var lineCount = Math.Max(current.LineItems.Count, originalLines.Count);
        int ReleaseCount(int line) => Math.Max(
            line < current.LineItems.Count ? current.LineItems[line].Releases?.Count ?? 0 : 0,
            line < originalLines.Count ? originalLines[line].Releases?.Count ?? 0 : 0);

        var properties = PurchaseOrderFieldCatalog.Properties;
        var paths = new List<FieldPath>();
        paths.AddRange(properties.Where(property => !property.StartsWith(LinePrefix, StringComparison.Ordinal)).Select(FieldPath.Parse));
        for (var line = 0; line < lineCount; line++)
        {
            foreach (var property in properties.Where(property => property.StartsWith(LinePrefix, StringComparison.Ordinal) && !property.StartsWith(ReleasePrefix, StringComparison.Ordinal)))
            {
                paths.Add(FieldPath.LineItem(line, property[LinePrefix.Length..]));
            }

            for (var release = 0; release < ReleaseCount(line); release++)
            {
                foreach (var property in properties.Where(property => property.StartsWith(ReleasePrefix, StringComparison.Ordinal)))
                {
                    paths.Add(FieldPath.Release(line, release, property[ReleasePrefix.Length..]));
                }
            }
        }

        return paths.Select(path =>
        {
            var value = PurchaseOrderFieldCatalog.GetValue(currentOrder, path);
            var original = originalOrder is null ? null : PurchaseOrderFieldCatalog.GetValue(originalOrder, path);
            var correction = correctionsByField.GetValueOrDefault(path.Value);
            var resolution = resolutions.GetValueOrDefault(path.Value);
            var state = states.GetValueOrDefault(path.Value);
            var selected = resolution?.SelectedCandidateId is { } id ? candidatesById.GetValueOrDefault(id) : null;

            var source = correction is not null ? FieldValueSource.Correction : value is not null ? FieldValueSource.Extraction : FieldValueSource.None;
            FieldExtractionState? extractionState = state?.State ?? (original is null ? FieldExtractionState.Missing : null);
            return new FieldView(
                path.Value,
                path.LineIndex,
                path.ReleaseIndex,
                path.Kind,
                IsEditable(path),
                value is null ? null : PurchaseOrderExtractionJson.ToFieldValueDto(value),
                original is null ? null : PurchaseOrderExtractionJson.ToFieldValueDto(original),
                source,
                extractionState,
                state?.OcrConfidence,
                selected?.Id,
                candidatesByField[path.Value].Count(),
                selected?.Evidence ?? [],
                correction is null ? null : new FieldCorrectionInfo(correction.CorrectedBy, correction.CorrectedAt, correction.Comment, correction.SourceCandidateId));
        }).ToList();
    }

    /// <summary>Decision D12: only header and party fields can be corrected; line items and releases are read-only.</summary>
    public static bool IsEditable(FieldPath field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.LineIndex is null;
    }

    /// <summary>The lowest OCR confidence of a candidate's evidence, or null for PDF text.</summary>
    public static double? OcrConfidence(FieldCandidateDto candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var confidences = candidate.Evidence.Where(evidence => evidence.OcrConfidence.HasValue).Select(evidence => evidence.OcrConfidence!.Value).ToList();
        return confidences.Count == 0 ? null : confidences.Min();
    }
}
