using System.Text;
using Smajo.Epicor.POProcessor.Domain.Customers;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.Documents.Processing;

/// <summary>
/// Identifies the customer (the buyer on the PO) from the extracted values with the configured mappings. Mappings are
/// evaluated by priority; the first priority level with any match decides: exactly one customer → Matched, several →
/// Conflict. No match at all → Unidentified. Nothing is inferred and no customer is ever created.
/// </summary>
public static class CustomerMatcher
{
    public static (CustomerMatchStatus Status, Guid? CustomerId) Match(PurchaseOrder? purchaseOrder, IReadOnlyList<CustomerMapping> mappings)
    {
        if (purchaseOrder is null || mappings.Count == 0)
        {
            return (CustomerMatchStatus.Unidentified, null);
        }

        foreach (var level in mappings.GroupBy(mapping => mapping.Priority).OrderBy(group => group.Key))
        {
            var matched = level
                .Where(mapping => Matches(purchaseOrder, mapping))
                .Select(mapping => mapping.CustomerId)
                .Distinct()
                .ToList();

            if (matched.Count == 1)
            {
                return (CustomerMatchStatus.Matched, matched[0]);
            }

            if (matched.Count > 1)
            {
                return (CustomerMatchStatus.Conflict, null);
            }
        }

        return (CustomerMatchStatus.Unidentified, null);
    }

    /// <summary>The normalised form of a value for a match type (also used when an administrator saves a mapping).</summary>
    public static string? Normalize(string? value, CustomerMatchType matchType)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        var normalized = matchType switch
        {
            CustomerMatchType.Exact => trimmed,
            CustomerMatchType.NormalizedText => LettersAndDigits(trimmed, keepSpaces: true),
            CustomerMatchType.TaxId => LettersAndDigits(trimmed, keepSpaces: false),
            CustomerMatchType.EmailDomain => trimmed.Contains('@', StringComparison.Ordinal) ? trimmed[(trimmed.LastIndexOf('@') + 1)..].ToUpperInvariant() : trimmed.ToUpperInvariant(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static bool Matches(PurchaseOrder purchaseOrder, CustomerMapping mapping)
    {
        if (!FieldPath.TryParse(mapping.SourceField, out var field) || field.LineIndex is not null)
        {
            return false;
        }

        var value = PurchaseOrderFieldCatalog.GetValue(purchaseOrder, field)?.ToString();
        var normalized = Normalize(value, mapping.MatchType);
        if (normalized is null)
        {
            return false;
        }

        // A tax id is often printed with its country prefix ("PL 123…" vs "123…"); compare without it too.
        return mapping.MatchType == CustomerMatchType.TaxId
            ? normalized == mapping.NormalizedMatchValue || StripCountryPrefix(normalized) == StripCountryPrefix(mapping.NormalizedMatchValue)
            : normalized == mapping.NormalizedMatchValue;
    }

    /// <summary>Upper-case letters and digits; other characters become single spaces (or are dropped).</summary>
    private static string LettersAndDigits(string value, bool keepSpaces)
    {
        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var character in value)
        {
            if (char.IsLetterOrDigit(character))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                pendingSpace = false;
                builder.Append(char.ToUpperInvariant(character));
            }
            else if (keepSpaces)
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }

    private static string StripCountryPrefix(string taxId) =>
        taxId.Length > 2 && char.IsLetter(taxId[0]) && char.IsLetter(taxId[1]) && char.IsDigit(taxId[2]) ? taxId[2..] : taxId;
}
