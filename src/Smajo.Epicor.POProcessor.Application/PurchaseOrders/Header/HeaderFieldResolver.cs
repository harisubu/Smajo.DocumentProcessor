using System.Globalization;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>The header fields handled in Phase 5 and the key fields that decide completeness.</summary>
public static class HeaderFields
{
    /// <summary>Every field the Phase 5 header strategies can propose (resolved or reported as <c>NoCandidate</c>).</summary>
    public static IReadOnlyList<FieldPath> All { get; } =
    [
        PurchaseOrderFields.PurchaseOrderNumber, PurchaseOrderFields.OrderDate, PurchaseOrderFields.RevisionNumber, PurchaseOrderFields.RevisionDate,
        PurchaseOrderFields.ShippingMethod,
        PurchaseOrderFields.DocumentType, PurchaseOrderFields.Currency, PurchaseOrderFields.BillToAddress, PurchaseOrderFields.ShipToAddress, PurchaseOrderFields.DeliveryAddress,
        PurchaseOrderFields.PaymentTerms, PurchaseOrderFields.DeliveryTerms, PurchaseOrderFields.RequestedDeliveryDate, PurchaseOrderFields.ExpectedDeliveryDate,
        PurchaseOrderFields.Subtotal, PurchaseOrderFields.DiscountAmount, PurchaseOrderFields.TaxAmount, PurchaseOrderFields.FreightAmount,
        PurchaseOrderFields.OtherCharges, PurchaseOrderFields.GrandTotal,
        .. new[] { "supplier", "buyer" }.SelectMany(role => new[] { "name", "address", "taxRegistrationId", "email", "phone", "externalId" }
            .Select(property => FieldPath.Parse($"{role}.{property}"))),
        .. new[] { "name", "email", "phone" }.Select(property => FieldPath.Parse($"buyerContact.{property}")),
    ];

    /// <summary>
    /// Fields without which a header is considered incomplete (<see cref="PurchaseOrderExtractionStatus.PartiallyCompleted"/>):
    /// the purchase order number and the order date. This is an extraction-completeness rule, not business validation.
    /// </summary>
    public static IReadOnlyList<FieldPath> Key { get; } = [PurchaseOrderFields.PurchaseOrderNumber, PurchaseOrderFields.OrderDate];
}

/// <summary>
/// Resolves header candidates deterministically, without any combined confidence score:
/// <list type="bullet">
/// <item>All candidates of a field carry the same value: <c>Resolved</c>. The preferred occurrence is selected (value to
/// the right of its label before below/block; then the earliest page; then the highest position) and the other
/// occurrences are rejected as duplicates with an explanation.</item>
/// <item>Candidates carry different values (including ambiguous dates or amounts): <c>Ambiguous</c>, all undecided, so
/// the result requires review. Conflicts are never silently decided.</item>
/// <item>No candidate for a Phase 5 header field: <c>NoCandidate</c>.</item>
/// </list>
/// OCR confidence is not used for selection: it describes character recognition, not which candidate is the field.
/// </summary>
public sealed class HeaderFieldResolver : IFieldResolver
{
    public static readonly ExtractionStrategyId ResolverId = new("header.resolver");

    private readonly IReadOnlyList<LayoutProfile> _profiles;

    public HeaderFieldResolver(IOptions<PurchaseOrderExtractionOptions>? options = null)
    {
        _profiles = options?.Value.LayoutProfiles ?? [];
    }

    public IReadOnlyList<FieldResolution> Resolve(IReadOnlyList<FieldCandidate> candidates, PurchaseOrderExtractionContext context)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        var byField = candidates.GroupBy(candidate => candidate.Field).ToDictionary(group => group.Key, group => group.ToList());
        var fields = HeaderFields.All.Concat(byField.Keys.Where(field => !HeaderFields.All.Contains(field))).ToList();
        var resolutions = new List<FieldResolution>(fields.Count);
        var profile = context is null ? null : _profiles.FirstOrDefault(item => item.Matches(context.Pages.Select(page => page.Text)));
        var dateOrders = WithProfile(DocumentDateOrders(candidates), profile);
        var decimalSeparator = WithProfile(DocumentDecimalSeparator(candidates), profile);

        foreach (var field in fields)
        {
            if (!byField.TryGetValue(field, out var fieldCandidates))
            {
                resolutions.Add(new FieldResolution(field, FieldResolutionOutcome.NoCandidate, [], "No candidate was found for this field.", ResolverId));
                continue;
            }

            var distinctValues = fieldCandidates.Select(candidate => candidate.Value).Distinct().Count();
            if (distinctValues > 1)
            {
                if ((ResolveByDateOrder(field, fieldCandidates, dateOrders) ?? ResolveByDecimalSeparator(field, fieldCandidates, decimalSeparator)) is { } byConvention)
                {
                    resolutions.Add(byConvention);
                    continue;
                }

                resolutions.Add(new FieldResolution(
                    field,
                    FieldResolutionOutcome.Ambiguous,
                    fieldCandidates.Select(candidate => new CandidateDecision(candidate.Id, CandidateDecisionStatus.Undecided)).ToList(),
                    string.Create(CultureInfo.InvariantCulture, $"{fieldCandidates.Count} candidates with {distinctValues} different values; requires review."),
                    ResolverId));
                continue;
            }

            resolutions.Add(ResolveIdentical(field, fieldCandidates, [], null));
        }

        return resolutions;
    }

    /// <summary>
    /// Candidates that all carry the same value: the preferred occurrence is selected, the others are rejected as
    /// duplicates; <paramref name="rejected"/> are additional, already-decided rejections.
    /// </summary>
    private static FieldResolution ResolveIdentical(FieldPath field, List<FieldCandidate> fieldCandidates, IReadOnlyList<CandidateDecision> rejected, string? reason)
    {
        var ordered = fieldCandidates.OrderBy(Preference).ThenBy(candidate => candidate.Evidence[0].PageNumber)
            .ThenBy(candidate => candidate.Evidence[0].BoundingBox?.Y ?? 1).ToList();
        var selected = ordered[0];
        var decisions = ordered.Select(candidate => candidate == selected
            ? new CandidateDecision(candidate.Id, CandidateDecisionStatus.Selected)
            : new CandidateDecision(candidate.Id, CandidateDecisionStatus.Rejected,
                string.Create(CultureInfo.InvariantCulture, $"Duplicate occurrence of the selected value (page {candidate.Evidence[0].PageNumber}).")))
            .Concat(rejected)
            .ToList();

        var explanation = ordered.Count == 1
            ? "Single candidate."
            : string.Create(CultureInfo.InvariantCulture, $"{ordered.Count} occurrences with the same value; selected the {Describe(selected)} occurrence on page {selected.Evidence[0].PageNumber}.");
        return new FieldResolution(field, FieldResolutionOutcome.Resolved, decisions, reason is null ? explanation : $"{reason} {explanation}", ResolverId);
    }

    /// <summary>
    /// The day/month order of numeric dates, per separator ('/' or '-'), that the document itself proves: another date of
    /// the same notation that fits only one order (<c>5/23/2026</c> → month first). A separator with proofs of both orders
    /// proves nothing, so its dates stay ambiguous.
    /// </summary>
    private static Dictionary<char, (NumericDateOrder Order, string Proof)> DocumentDateOrders(IReadOnlyList<FieldCandidate> candidates)
    {
        var orders = new Dictionary<char, (NumericDateOrder Order, string Proof)>();
        var proofs = candidates.Where(candidate => candidate.Value.Kind == FieldValueKind.Date)
            .Select(candidate => (Text: RawText(candidate), Proof: HeaderValueParsers.ProvenNumericDateOrder(RawText(candidate))))
            .Where(item => item.Proof is not null)
            .GroupBy(item => item.Proof!.Value.Separator);
        foreach (var group in proofs)
        {
            var distinct = group.Select(item => item.Proof!.Value.Order).Distinct().ToList();
            if (distinct.Count == 1)
            {
                orders[group.Key] = (distinct[0], group.First().Text);
            }
        }

        return orders;
    }

    /// <summary>
    /// Track C: the two readings of a date such as <c>4/6/2026</c> are decided by the document's proven date order
    /// (<see cref="DocumentDateOrders"/>). The other reading is rejected with the proof as its reason. Applies only when
    /// every remaining candidate then carries the same value; otherwise the field stays ambiguous.
    /// </summary>
    private static FieldResolution? ResolveByDateOrder(FieldPath field, List<FieldCandidate> fieldCandidates, Dictionary<char, (NumericDateOrder Order, string Proof)> orders)
    {
        if (orders.Count == 0 || fieldCandidates.Any(candidate => candidate.Value.Kind != FieldValueKind.Date))
        {
            return null;
        }

        var kept = new List<FieldCandidate>();
        var rejected = new List<CandidateDecision>();
        string? proof = null;
        foreach (var candidate in fieldCandidates)
        {
            var text = RawText(candidate);
            if (HeaderValueParsers.MatchesNumericDateOrder(text, candidate.Value.Date!.Value, NumericDateOrder.MonthFirst) is { } probe
                && orders.TryGetValue(probe.Separator, out var order)
                && HeaderValueParsers.MatchesNumericDateOrder(text, candidate.Value.Date.Value, order.Order) is { Matches: false })
            {
                proof = string.Create(CultureInfo.InvariantCulture,
                    $"'{text}' read {(order.Order == NumericDateOrder.MonthFirst ? "month first" : "day first")}, as proven by '{order.Proof}' on the same document.");
                rejected.Add(new CandidateDecision(candidate.Id, CandidateDecisionStatus.Rejected,
                    string.Create(CultureInfo.InvariantCulture, $"Reading inconsistent with the document's date order ({(order.Order == NumericDateOrder.MonthFirst ? "month" : "day")} first, proven by '{order.Proof}').")));
                continue;
            }

            kept.Add(candidate);
        }

        return rejected.Count > 0 && kept.Count > 0 && kept.Select(candidate => candidate.Value).Distinct().Count() == 1
            ? ResolveIdentical(field, kept, rejected, proof)
            : null;
    }

    /// <summary>
    /// Track D: the decimal separator that the document's own amounts and quantities prove ("458,58" → ','), with the
    /// first proof; null when none proves one or they contradict each other.
    /// </summary>
    private static (char Separator, string Proof)? DocumentDecimalSeparator(IReadOnlyList<FieldCandidate> candidates)
    {
        var proofs = candidates.Where(candidate => candidate.Value.Kind is FieldValueKind.Money or FieldValueKind.Decimal)
            .Select(candidate => (Text: RawText(candidate), Separator: HeaderValueParsers.ProvenDecimalSeparator(RawText(candidate))))
            .Where(item => item.Separator is not null)
            .ToList();
        return proofs.Select(item => item.Separator).Distinct().Count() == 1 ? (proofs[0].Separator!.Value, proofs[0].Text) : null;
    }

    /// <summary>
    /// Track D: a configured layout-profile convention applies only where the document proves nothing; a document proof
    /// that contradicts the profile proves nothing either (the values stay ambiguous rather than one source winning).
    /// </summary>
    private static Dictionary<char, (NumericDateOrder Order, string Proof)> WithProfile(Dictionary<char, (NumericDateOrder Order, string Proof)> orders, LayoutProfile? profile)
    {
        if (profile?.NumericDateOrder is not { } configured)
        {
            return orders;
        }

        foreach (var separator in new[] { '/', '-' })
        {
            if (!orders.TryGetValue(separator, out var proven))
            {
                orders[separator] = (configured, $"layout profile '{profile.Name}'");
            }
            else if (proven.Order != configured)
            {
                orders.Remove(separator);
            }
        }

        return orders;
    }

    private static (char Separator, string Proof)? WithProfile((char Separator, string Proof)? proven, LayoutProfile? profile)
    {
        if (profile?.DecimalSeparatorChar is not { } configured)
        {
            return proven;
        }

        return proven is null ? (configured, $"layout profile '{profile.Name}'") : proven.Value.Separator == configured ? proven : null;
    }

    /// <summary>
    /// Track D: the two readings of an amount such as <c>1,375</c> (1375 or 1.375) are decided by the decimal separator of
    /// the document (<see cref="DocumentDecimalSeparator"/>) or of its layout profile. The other reading is rejected with
    /// the proof as its reason; applies only when every remaining candidate then carries the same value.
    /// </summary>
    private static FieldResolution? ResolveByDecimalSeparator(FieldPath field, List<FieldCandidate> fieldCandidates, (char Separator, string Proof)? decimalSeparator)
    {
        if (decimalSeparator is not { } convention || fieldCandidates.Any(candidate => candidate.Value.Kind is not (FieldValueKind.Money or FieldValueKind.Decimal)))
        {
            return null;
        }

        var kept = new List<FieldCandidate>();
        var rejected = new List<CandidateDecision>();
        string? explanation = null;
        foreach (var candidate in fieldCandidates)
        {
            var amount = candidate.Value.Kind == FieldValueKind.Money ? candidate.Value.Money!.Amount : candidate.Value.Decimal!.Value;
            var text = RawText(candidate);
            if (HeaderValueParsers.AmbiguousAmountReading(text, amount) is { } reading && reading.IsDecimalReading != (reading.Separator == convention.Separator))
            {
                explanation = string.Create(CultureInfo.InvariantCulture,
                    $"'{text}' read with '{convention.Separator}' as the decimal separator, as proven by '{convention.Proof}'.");
                rejected.Add(new CandidateDecision(candidate.Id, CandidateDecisionStatus.Rejected,
                    string.Create(CultureInfo.InvariantCulture, $"Reading inconsistent with the document's decimal separator ('{convention.Separator}', proven by '{convention.Proof}').")));
                continue;
            }

            kept.Add(candidate);
        }

        return rejected.Count > 0 && kept.Count > 0 && kept.Select(candidate => candidate.Value).Distinct().Count() == 1
            ? ResolveIdentical(field, kept, rejected, explanation)
            : null;
    }

    private static string RawText(FieldCandidate candidate) => candidate.RawText ?? candidate.Evidence[0].SourceText;

    /// <summary>Right-of-label values are the most direct label/value relationship, then below, then block.</summary>
    private static int Preference(FieldCandidate candidate) => candidate.StrategyId.Value switch
    {
        var id when id.EndsWith(".right", StringComparison.Ordinal) => 0,
        var id when id.EndsWith(".below", StringComparison.Ordinal) => 1,
        _ => 2,
    };

    private static string Describe(FieldCandidate candidate) => Preference(candidate) switch
    {
        0 => "same-line",
        1 => "below-label",
        _ when candidate.StrategyId.Value.EndsWith(".title", StringComparison.Ordinal) => "title",
        _ => "block",
    };
}
