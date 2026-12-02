using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders;

/// <summary>Policy for purchase-order extraction. Bound from the <c>PurchaseOrderExtraction</c> configuration section.</summary>
public sealed class PurchaseOrderExtractionOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "PurchaseOrderExtraction";

    /// <summary>Default <see cref="LowConfidenceThreshold"/>.</summary>
    public const double DefaultLowConfidenceThreshold = 0.70;

    /// <summary>
    /// A resolved value whose OCR evidence has an engine confidence (lowest word, 0..1) below this threshold is
    /// <see cref="FieldExtractionState.LowConfidence"/>: the value is kept as read, flagged and sent for review. 0
    /// disables the check. Values from the PDF text layer have no OCR confidence and are never low-confidence.
    /// </summary>
    public double LowConfidenceThreshold { get; set; } = DefaultLowConfidenceThreshold;

    /// <summary>
    /// Layout profiles (Track C): extraction rules for a specific document layout, applied only to documents that
    /// contain all of a profile's <see cref="LayoutProfile.Markers"/>. Generic extraction always runs; a profile only adds
    /// candidates. Profiles describe layouts, never customer or supplier data. Empty by default.
    /// </summary>
    public List<LayoutProfile> LayoutProfiles { get; set; } = [];
}

/// <summary>Extraction rules for one document layout (for example the Epicor standard purchase-order form).</summary>
public sealed class LayoutProfile
{
    /// <summary>A short name, used in rule ids and explanations.</summary>
    public string Name { get; set; } = "";

    /// <summary>Texts that identify the layout; all must appear in the document text (case-insensitive).</summary>
    public List<string> Markers { get; set; } = [];

    /// <summary>
    /// When set, the unlabelled letterhead on page 1 (the lines above the first line with this label, for example
    /// "PO Number") is read as the <b>buyer</b> organisation: the issuing company of a purchase order.
    /// </summary>
    public string? BuyerLetterheadAnchor { get; set; }

    /// <summary>Right edge (normalised page width, 0..1) of the letterhead's name/address column.</summary>
    public double LetterheadMaxX { get; set; } = 0.5;

    /// <summary>
    /// Track D: the day/month order of numeric slash/dash dates on this layout, <c>"DayFirst"</c> or <c>"MonthFirst"</c>.
    /// Used only when the document itself proves no order; a contradicting document proof leaves dates ambiguous.
    /// Null (default): no configured order.
    /// </summary>
    public string? DateOrder { get; set; }

    /// <summary>
    /// Track D: the decimal separator of amounts and quantities on this layout, <c>"."</c> or <c>","</c>. Used only for
    /// values that fit both readings ("1,375") when the document's own numbers prove no separator. Null: none configured.
    /// </summary>
    public string? DecimalSeparator { get; set; }

    internal Header.NumericDateOrder? NumericDateOrder => DateOrder?.Trim() switch
    {
        null or "" => null,
        var value when value.Equals("DayFirst", StringComparison.OrdinalIgnoreCase) => Header.NumericDateOrder.DayFirst,
        var value when value.Equals("MonthFirst", StringComparison.OrdinalIgnoreCase) => Header.NumericDateOrder.MonthFirst,
        _ => throw new InvalidOperationException($"Layout profile '{Name}': DateOrder must be DayFirst or MonthFirst."),
    };

    internal char? DecimalSeparatorChar => DecimalSeparator?.Trim() switch
    {
        null or "" => null,
        "." => '.',
        "," => ',',
        _ => throw new InvalidOperationException($"Layout profile '{Name}': DecimalSeparator must be '.' or ','."),
    };

    /// <summary>Whether the document contains every marker.</summary>
    public bool Matches(IEnumerable<string> pageTexts) =>
        Markers.Count > 0 && Markers.All(marker => pageTexts.Any(text => text.Contains(marker, StringComparison.OrdinalIgnoreCase)));
}

/// <summary>The business state of one extracted field, for review and downstream processing.</summary>
public enum FieldExtractionState
{
    /// <summary>A single value was determined from reliable evidence.</summary>
    Extracted = 1,

    /// <summary>A value was determined, but its OCR evidence is below the confidence threshold; requires review.</summary>
    LowConfidence = 2,

    /// <summary>Different values were found; none was selected; requires review.</summary>
    Ambiguous = 3,

    /// <summary>No value was found on the document. Nothing is inferred or defaulted.</summary>
    Missing = 4,

    /// <summary>Candidates were found, but all were rejected.</summary>
    Rejected = 5,
}

/// <summary>The state of one field, with the OCR confidence of the selected value when it was read by OCR.</summary>
public sealed record FieldState(FieldPath Field, FieldExtractionState State, double? OcrConfidence);

/// <summary>
/// Derives one <see cref="FieldState"/> per resolved field from the resolutions, the selected candidates and the
/// <see cref="LowConfidenceWarningCode"/> warnings (the single source of the low-confidence decision).
/// </summary>
public static class FieldStates
{
    /// <summary>Warning code for a resolved value with low OCR confidence.</summary>
    public const string LowConfidenceWarningCode = "Field.LowConfidence";

    /// <summary>The lowest OCR confidence of a candidate's evidence, or null when no evidence carries one (PDF text).</summary>
    public static double? OcrConfidence(FieldCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var confidences = candidate.Evidence.Where(evidence => evidence.OcrConfidence.HasValue).Select(evidence => evidence.OcrConfidence!.Value).ToList();
        return confidences.Count == 0 ? null : confidences.Min();
    }

    public static IReadOnlyList<FieldState> Derive(PurchaseOrderExtractionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var lowConfidence = result.Warnings.Where(warning => warning.Code == LowConfidenceWarningCode && warning.Field is not null)
            .Select(warning => warning.Field!).ToHashSet();
        var candidates = result.Candidates.ToDictionary(candidate => candidate.Id);

        return result.Resolutions.Select(resolution =>
        {
            var selected = resolution.SelectedCandidateId is { } id && candidates.TryGetValue(id, out var candidate) ? candidate : null;
            var state = resolution.Outcome switch
            {
                FieldResolutionOutcome.Resolved => lowConfidence.Contains(resolution.Field) ? FieldExtractionState.LowConfidence : FieldExtractionState.Extracted,
                FieldResolutionOutcome.Ambiguous => FieldExtractionState.Ambiguous,
                FieldResolutionOutcome.AllRejected => FieldExtractionState.Rejected,
                _ => FieldExtractionState.Missing,
            };
            return new FieldState(resolution.Field, state, selected is null ? null : OcrConfidence(selected));
        }).ToList();
    }
}
