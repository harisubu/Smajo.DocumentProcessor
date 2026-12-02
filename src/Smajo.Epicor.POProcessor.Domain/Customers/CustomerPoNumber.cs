using System.Text;

namespace Smajo.Epicor.POProcessor.Domain.Customers;

/// <summary>
/// The customer's purchase-order number as a business key. Normalisation is deliberately conservative (trimmed,
/// upper-case invariant, whitespace removed), so different printings of the same number match ("po 1001" =
/// "PO1001") while real differences such as separators or leading zeros are kept ("PO-1001" ≠ "PO1001").
/// </summary>
public static class CustomerPoNumber
{
    /// <summary>The normalised form, or null when <paramref name="value"/> is empty.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (!char.IsWhiteSpace(character))
            {
                builder.Append(char.ToUpperInvariant(character));
            }
        }

        return builder.ToString();
    }
}
