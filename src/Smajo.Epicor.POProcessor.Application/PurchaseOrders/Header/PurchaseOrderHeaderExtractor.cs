using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>
/// Orchestrates purchase-order extraction (header, Phase 5; line items, Phase 6) over the Phase 4 lifecycle:
/// NotStarted → InProgress → Completed / PartiallyCompleted / RequiresReview, or Failed on unexpected errors.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Runs every registered <see cref="IFieldExtractionStrategy"/> (header) and <see cref="ILineItemExtractor"/>
/// (line-item candidates, row provenance and warnings), resolves all candidates with <see cref="IFieldResolver"/> and lets
/// the Phase 4 result assemble the purchase order from the selected candidates only.</item>
/// <item>Status: any ambiguous field → <c>RequiresReview</c>; otherwise a key field (<see cref="HeaderFields.Key"/>) not
/// resolved → <c>PartiallyCompleted</c>; otherwise <c>Completed</c>. Warnings name the ambiguous and missing key fields.</item>
/// <item>Every registered <see cref="IPurchaseOrderValidator"/> (since Phase 6f the arithmetic consistency validator)
/// reports on the assembled purchase order into <c>validation</c>. Validation is non-destructive; a Warning- or
/// Error-level issue raises the status to <c>RequiresReview</c> (<see cref="WithValidation"/>), Information notes do
/// not. With no validator registered, <c>validation</c> is null.</item>
/// <item>Cancellation propagates. Any other exception fails the extraction with the exception type only (no document
/// content), keeping the candidates collected so far.</item>
/// </list>
/// Logs contain counts and status only, never document text.
/// </remarks>
public sealed partial class PurchaseOrderHeaderExtractor : IPurchaseOrderExtractor
{
    private readonly IReadOnlyList<IFieldExtractionStrategy> _strategies;
    private readonly IReadOnlyList<ILineItemExtractor> _lineItemExtractors;
    private readonly IFieldResolver _resolver;
    private readonly IReadOnlyList<IPurchaseOrderValidator> _validators;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PurchaseOrderHeaderExtractor> _logger;
    private readonly double _lowConfidenceThreshold;

    public PurchaseOrderHeaderExtractor(
        IEnumerable<IFieldExtractionStrategy> strategies,
        IEnumerable<ILineItemExtractor> lineItemExtractors,
        IFieldResolver resolver,
        IEnumerable<IPurchaseOrderValidator> validators,
        TimeProvider timeProvider,
        ILogger<PurchaseOrderHeaderExtractor> logger,
        IOptions<PurchaseOrderExtractionOptions>? options = null)
    {
        _strategies = strategies.ToList();
        _lineItemExtractors = lineItemExtractors.ToList();
        _resolver = resolver;
        _validators = validators.ToList();
        _timeProvider = timeProvider;
        _logger = logger;
        _lowConfidenceThreshold = options?.Value.LowConfidenceThreshold ?? PurchaseOrderExtractionOptions.DefaultLowConfidenceThreshold;
    }

    /// <inheritdoc />
    public async Task<PurchaseOrderExtractionResult> ExtractAsync(PurchaseOrderExtractionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var result = PurchaseOrderExtractionResult.NotStarted(PurchaseOrderExtractionId.New(), context.DocumentId).Start(_timeProvider.GetUtcNow());
        var candidates = new List<FieldCandidate>();
        try
        {
            foreach (var strategy in _strategies)
            {
                candidates.AddRange(await strategy.ProposeCandidatesAsync(context, cancellationToken));
            }

            // Line items (Phase 6c): candidates go through the same resolver; rows and warnings are added to the result.
            var lineItems = _lineItemExtractors.Select(extractor => extractor.Extract(context, cancellationToken)).ToList();
            candidates.AddRange(lineItems.SelectMany(extraction => extraction.Candidates));
            var lineItemRows = lineItems.SelectMany(extraction => extraction.Rows).ToList();

            cancellationToken.ThrowIfCancellationRequested();
            var resolutions = _resolver.Resolve(candidates, context);
            var status = Status(resolutions, out var warnings);
            warnings.AddRange(lineItems.SelectMany(extraction => extraction.Warnings));

            var purchaseOrder = PurchaseOrderAssembler.WithLineItemCount(PurchaseOrderAssembler.Assemble(candidates, resolutions), lineItemRows.Count);
            status = WithDocumentType(status, purchaseOrder.Header.DocumentType, warnings);
            status = WithLowConfidence(status, candidates, resolutions, _lowConfidenceThreshold, warnings);
            var validation = _validators.Count == 0
                ? null
                : new ValidationReport(_validators.SelectMany(validator => validator.Validate(purchaseOrder, context).Issues).ToList());
            status = WithValidation(status, validation);

            var finished = result.Finish(status, candidates, resolutions, warnings, validation, _timeProvider.GetUtcNow(), lineItemRows);
            LogCompleted(finished.Status, candidates.Count, resolutions.Count(resolution => resolution.Outcome == FieldResolutionOutcome.Resolved),
                resolutions.Count(resolution => resolution.Outcome == FieldResolutionOutcome.Ambiguous));
            return finished;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogFailed(exception.GetType().Name);
            return result.Fail(
                new ExtractionFailure("Extraction.UnexpectedError", $"Header extraction failed unexpectedly ({exception.GetType().Name})."),
                _timeProvider.GetUtcNow(),
                candidates);
        }
    }

    /// <summary>
    /// Phase 6f closure: a validation issue of severity Warning or Error (for example <c>Consistency.LineAmountMismatch</c>
    /// or <c>Consistency.CurrencyMismatch</c>) raises <c>Completed</c> and <c>PartiallyCompleted</c> to <c>RequiresReview</c>
    /// (the same precedence as an ambiguous field). <c>RequiresReview</c> stays; Information notes such as
    /// <c>Consistency.NotChecked</c> never change the status. Nothing else of the result changes.
    /// </summary>
    internal static PurchaseOrderExtractionStatus WithValidation(PurchaseOrderExtractionStatus status, ValidationReport? validation) =>
        status is PurchaseOrderExtractionStatus.Completed or PurchaseOrderExtractionStatus.PartiallyCompleted
            && validation is not null
            && validation.Issues.Any(issue => issue.Severity is ValidationSeverity.Warning or ValidationSeverity.Error)
                ? PurchaseOrderExtractionStatus.RequiresReview
                : status;

    /// <summary>
    /// Document classification outcome:
    /// <list type="bullet">
    /// <item>A non-purchase-order document (<see cref="PurchaseOrderDocumentType.Unsupported"/>): warning
    /// <c>DocumentType.Unsupported</c> and <c>RequiresReview</c>; the extracted values are kept, never discarded.</item>
    /// <item>No document title (<see cref="PurchaseOrderDocumentType.Unknown"/>, resolution <c>NoCandidate</c>): possibly
    /// a purchase order in an unrecognised format; no warning, the status is unchanged.</item>
    /// <item>Conflicting titles are already reported as an ambiguous field (<c>Header.FieldAmbiguous</c>).</item>
    /// </list>
    /// </summary>
    internal static PurchaseOrderExtractionStatus WithDocumentType(
        PurchaseOrderExtractionStatus status, PurchaseOrderDocumentType type, List<ExtractionWarning> warnings)
    {
        if (type == PurchaseOrderDocumentType.Unsupported)
        {
            warnings.Add(new ExtractionWarning(
                "DocumentType.Unsupported", "The document title identifies a document that is not a purchase order; it requires review.", PurchaseOrderFields.DocumentType));
            return status is PurchaseOrderExtractionStatus.Completed or PurchaseOrderExtractionStatus.PartiallyCompleted
                ? PurchaseOrderExtractionStatus.RequiresReview
                : status;
        }

        return status;
    }

    /// <summary>
    /// A resolved value whose OCR evidence is below <paramref name="threshold"/> (lowest word confidence, see
    /// <see cref="FieldStates.OcrConfidence"/>) keeps its value as read, gets a <see cref="FieldStates.LowConfidenceWarningCode"/>
    /// warning with field and page, and raises <c>Completed</c>/<c>PartiallyCompleted</c> to <c>RequiresReview</c>.
    /// The value is never corrected or dropped. A threshold of 0 disables the check.
    /// </summary>
    internal static PurchaseOrderExtractionStatus WithLowConfidence(
        PurchaseOrderExtractionStatus status, IReadOnlyList<FieldCandidate> candidates, IReadOnlyList<FieldResolution> resolutions, double threshold, List<ExtractionWarning> warnings)
    {
        if (threshold <= 0)
        {
            return status;
        }

        var byId = candidates.ToDictionary(candidate => candidate.Id);
        var found = false;
        foreach (var resolution in resolutions.Where(resolution => resolution.Outcome == FieldResolutionOutcome.Resolved))
        {
            if (resolution.SelectedCandidateId is not { } id || !byId.TryGetValue(id, out var selected)
                || FieldStates.OcrConfidence(selected) is not { } confidence || confidence >= threshold)
            {
                continue;
            }

            var page = selected.Evidence.Where(evidence => evidence.OcrConfidence is not null).MinBy(evidence => evidence.OcrConfidence)!.PageNumber;
            warnings.Add(new ExtractionWarning(
                FieldStates.LowConfidenceWarningCode,
                string.Create(CultureInfo.InvariantCulture, $"The value was read by OCR with low confidence ({confidence:0.00}); it requires review."),
                resolution.Field,
                page));
            found = true;
        }

        return found && status is PurchaseOrderExtractionStatus.Completed or PurchaseOrderExtractionStatus.PartiallyCompleted
            ? PurchaseOrderExtractionStatus.RequiresReview
            : status;
    }

    private static PurchaseOrderExtractionStatus Status(IReadOnlyList<FieldResolution> resolutions, out List<ExtractionWarning> warnings)
    {
        warnings = [];
        foreach (var ambiguous in resolutions.Where(resolution => resolution.Outcome == FieldResolutionOutcome.Ambiguous))
        {
            // Line-item fields have their own code (Phase 6d decision); header fields keep the Phase 5 code.
            var code = ambiguous.Field.LineIndex is null ? "Header.FieldAmbiguous" : "LineItems.FieldAmbiguous";
            warnings.Add(new ExtractionWarning(code, "Several different values were found; the field requires review.", ambiguous.Field));
        }

        foreach (var key in HeaderFields.Key)
        {
            var resolution = resolutions.FirstOrDefault(item => item.Field == key);
            if (resolution?.Outcome is FieldResolutionOutcome.NoCandidate or FieldResolutionOutcome.AllRejected or null)
            {
                warnings.Add(new ExtractionWarning("Header.KeyFieldMissing", "A key header field could not be extracted.", key));
            }
        }

        if (resolutions.Any(resolution => resolution.Outcome == FieldResolutionOutcome.Ambiguous))
        {
            return PurchaseOrderExtractionStatus.RequiresReview;
        }

        return HeaderFields.Key.All(key => resolutions.Any(item => item.Field == key && item.Outcome == FieldResolutionOutcome.Resolved))
            ? PurchaseOrderExtractionStatus.Completed
            : PurchaseOrderExtractionStatus.PartiallyCompleted;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Header extraction finished: {Status}. Candidates: {CandidateCount}, Resolved: {ResolvedCount}, Ambiguous: {AmbiguousCount}")]
    private partial void LogCompleted(PurchaseOrderExtractionStatus status, int candidateCount, int resolvedCount, int ambiguousCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Header extraction failed ({ExceptionType})")]
    private partial void LogFailed(string exceptionType);
}
