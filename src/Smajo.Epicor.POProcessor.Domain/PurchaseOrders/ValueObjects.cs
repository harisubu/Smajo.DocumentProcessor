using System.Globalization;
using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

/// <summary>
/// An ISO 4217 alphabetic currency code (three letters, stored upper case), for example <c>EUR</c>.
/// </summary>
/// <remarks>
/// Only the <b>format</b> is validated. The list of active codes is not embedded, because it changes over time and
/// historic documents may use withdrawn codes. No currency conversion is ever performed.
/// </remarks>
public sealed record CurrencyCode
{
    private CurrencyCode(string value)
    {
        Value = value;
    }

    /// <summary>Three upper-case ASCII letters.</summary>
    public string Value { get; }

    /// <exception cref="DomainException">The text is not three ASCII letters.</exception>
    public static CurrencyCode Create(string code) =>
        TryCreate(code, out var currency) ? currency : throw new DomainException("A currency code must consist of three ASCII letters (ISO 4217).");

    /// <summary>Accepts three ASCII letters in any case, ignoring surrounding whitespace.</summary>
    public static bool TryCreate(string? code, out CurrencyCode currency)
    {
        var trimmed = code?.Trim();
        if (trimmed is { Length: 3 } && trimmed.All(char.IsAsciiLetter))
        {
            currency = new CurrencyCode(trimmed.ToUpperInvariant());
            return true;
        }

        currency = null!;
        return false;
    }

    public override string ToString() => Value;
}

/// <summary>
/// A monetary amount with an optional currency. The amount is a <see cref="decimal"/>, never a floating-point type.
/// </summary>
/// <remarks>
/// The scale is preserved exactly as given (<c>12.5</c>, <c>12.50</c> and <c>12.500</c> stay distinguishable in their
/// text form); no rounding or arithmetic is performed. Negative amounts are allowed (credits, discounts). The currency
/// is optional because many documents state it once for the whole order (<see cref="PurchaseOrderHeader.Currency"/>).
/// </remarks>
public sealed record Money(decimal Amount, CurrencyCode? Currency = null)
{
    private const NumberStyles InvariantNumber = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    /// <summary>
    /// Parses an amount in the invariant format (optional leading sign, digits, optional '.' and decimals; no thousands
    /// separators, no currency symbols). Locale-specific formats belong to later extraction phases.
    /// </summary>
    public static bool TryParseInvariant(string? text, CurrencyCode? currency, out Money money)
    {
        if (decimal.TryParse(text?.Trim(), InvariantNumber, CultureInfo.InvariantCulture, out var amount))
        {
            money = new Money(amount, currency);
            return true;
        }

        money = null!;
        return false;
    }

    /// <summary>The amount in the invariant format, keeping its scale (for example <c>1375.00</c>).</summary>
    public string AmountText => Amount.ToString(CultureInfo.InvariantCulture);

    public override string ToString() => Currency is null ? AmountText : $"{AmountText} {Currency}";
}

/// <summary>
/// A postal address with optional structured components and the address text exactly as extracted.
/// </summary>
/// <remarks>
/// International addresses differ in structure, so every component is optional and <see cref="Lines"/> keeps
/// street/building lines in document order without interpretation. At least one component (or the original text)
/// must be present. <see cref="CountryCode"/> is validated as an ISO 3166-1 alpha-2 format; <see cref="Country"/> is
/// the country as written in the document.
/// </remarks>
public sealed record PostalAddress
{
    public PostalAddress(
        string? originalText = null,
        IReadOnlyList<string>? lines = null,
        string? city = null,
        string? region = null,
        string? postalCode = null,
        string? country = null,
        string? countryCode = null)
    {
        OriginalText = Text.Optional(originalText, nameof(originalText));
        Lines = (lines ?? []).Select(line => Text.Required(line, nameof(lines))).ToList();
        City = Text.Optional(city, nameof(city));
        Region = Text.Optional(region, nameof(region));
        PostalCode = Text.Optional(postalCode, nameof(postalCode));
        Country = Text.Optional(country, nameof(country));

        var code = Text.Optional(countryCode, nameof(countryCode));
        if (code is not null && (code.Length != 2 || !code.All(char.IsAsciiLetter)))
        {
            throw new DomainException("A country code must consist of two ASCII letters (ISO 3166-1 alpha-2).");
        }

        CountryCode = code?.ToUpperInvariant();

        if (OriginalText is null && Lines.Count == 0 && City is null && Region is null && PostalCode is null && Country is null && CountryCode is null)
        {
            throw new DomainException("An address must contain its original text or at least one component.");
        }
    }

    /// <summary>The address exactly as extracted (line breaks preserved), when available.</summary>
    public string? OriginalText { get; }

    /// <summary>Street, building or other address lines in document order.</summary>
    public IReadOnlyList<string> Lines { get; }

    public string? City { get; }

    /// <summary>State, province, county or region.</summary>
    public string? Region { get; }

    public string? PostalCode { get; }

    /// <summary>Country as written in the document.</summary>
    public string? Country { get; }

    /// <summary>ISO 3166-1 alpha-2 code (upper case), when known.</summary>
    public string? CountryCode { get; }

    public bool Equals(PostalAddress? other) =>
        other is not null
        && OriginalText == other.OriginalText
        && Lines.SequenceEqual(other.Lines)
        && City == other.City
        && Region == other.Region
        && PostalCode == other.PostalCode
        && Country == other.Country
        && CountryCode == other.CountryCode;

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(OriginalText);
        foreach (var line in Lines)
        {
            hash.Add(line);
        }

        hash.Add(City);
        hash.Add(Region);
        hash.Add(PostalCode);
        hash.Add(Country);
        hash.Add(CountryCode);
        return hash.ToHashCode();
    }
}

/// <summary>
/// A business party (supplier, buyer). Every attribute is optional because purchase orders legitimately omit them.
/// Text values are trimmed; blank text is rejected (use <see langword="null"/> for "not present").
/// </summary>
public sealed record Party
{
    /// <summary>A party about which nothing is known yet.</summary>
    public static Party Empty { get; } = new();

    /// <summary>Legal or display name as printed.</summary>
    public string? Name { get; init => field = Text.Optional(value, nameof(Name)); }

    public PostalAddress? Address { get; init; }

    /// <summary>VAT, GST or other tax registration identifier, as printed.</summary>
    public string? TaxRegistrationId { get; init => field = Text.Optional(value, nameof(TaxRegistrationId)); }

    /// <summary>E-mail address as printed (format not validated in Phase 4).</summary>
    public string? Email { get; init => field = Text.Optional(value, nameof(Email)); }

    /// <summary>Phone number as printed.</summary>
    public string? Phone { get; init => field = Text.Optional(value, nameof(Phone)); }

    /// <summary>Identifier of the party in an external system (for example an ERP supplier number).</summary>
    public string? ExternalId { get; init => field = Text.Optional(value, nameof(ExternalId)); }

    /// <summary>True when no attribute is known.</summary>
    public bool IsEmpty => Name is null && Address is null && TaxRegistrationId is null && Email is null && Phone is null && ExternalId is null;
}

/// <summary>Identifies an extracted source document (for example the processing id of an upload).</summary>
public sealed record DocumentId
{
    public DocumentId(Guid value)
    {
        Value = value != Guid.Empty ? value : throw new DomainException("A document id must not be empty.");
    }

    public Guid Value { get; }

    public static DocumentId New() => new(Guid.NewGuid());

    public override string ToString() => Value.ToString("D");
}

/// <summary>Identifies one purchase-order extraction run.</summary>
public sealed record PurchaseOrderExtractionId
{
    public PurchaseOrderExtractionId(Guid value)
    {
        Value = value != Guid.Empty ? value : throw new DomainException("An extraction id must not be empty.");
    }

    public Guid Value { get; }

    public static PurchaseOrderExtractionId New() => new(Guid.NewGuid());

    public override string ToString() => Value.ToString("D");
}

/// <summary>Identifies a field candidate within an extraction result.</summary>
public sealed record CandidateId
{
    public CandidateId(Guid value)
    {
        Value = value != Guid.Empty ? value : throw new DomainException("A candidate id must not be empty.");
    }

    public Guid Value { get; }

    public static CandidateId New() => new(Guid.NewGuid());

    public override string ToString() => Value.ToString("D");
}

/// <summary>
/// Identifies an extraction strategy or rule, for example <c>header.labelValue</c> or <c>profile.acme.v2</c> (future).
/// Letters, digits, '.', '-' and '_' only, so identifiers are stable in logs and JSON.
/// </summary>
public sealed record ExtractionStrategyId
{
    private const int MaxLength = 100;

    public ExtractionStrategyId(string value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLength || !char.IsAsciiLetter(trimmed[0])
            || !trimmed.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'))
        {
            throw new DomainException("A strategy id must start with a letter and contain only letters, digits, '.', '-' or '_' (max. 100).");
        }

        Value = trimmed;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>Shared text validation: optional values are null or non-blank; values are trimmed.</summary>
internal static class Text
{
    public static string? Optional(string? value, string name)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > 0 ? trimmed : throw new DomainException($"'{name}' must be omitted (null) or contain text.");
    }

    public static string Required(string? value, string name) =>
        Optional(value, name) ?? throw new DomainException($"'{name}' is required.");
}
