using System.Globalization;
using System.Text.RegularExpressions;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>The day/month order of numeric slash/dash dates.</summary>
internal enum NumericDateOrder
{
    DayFirst = 1,
    MonthFirst = 2,
}

/// <summary>
/// Deterministic, culture-independent interpretation of header values. When a text is genuinely ambiguous (for example
/// "03/04/2026" or "1,375") every interpretation is returned, so the resolver can leave the field for review instead of
/// guessing. Invalid values (for example 31.02.2026) yield no interpretation.
/// </summary>
internal static partial class HeaderValueParsers
{
    private const int MaxIdentifierLength = 40;
    private const int MaxAmountDigits = 18;

    private static readonly string[] MonthNames =
    [
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december",
    ];

    /// <summary>
    /// A form-template placeholder such as "[Company Name]", "[City, ST ZIP]" or "[Name, Phone #, E-mail]": the whole text
    /// is enclosed in square brackets and contains a letter. It is not a value. Bracketed numbers ("[12345]") are values.
    /// </summary>
    public static bool IsPlaceholder(string? text)
    {
        var value = text?.Trim().TrimEnd(',', ';');
        return value is { Length: > 2 } && value[0] == '[' && value[^1] == ']'
            && value.IndexOf(']', StringComparison.Ordinal) == value.Length - 1 && value.Any(char.IsLetter);
    }

    /// <summary>
    /// An identifier such as a PO, revision, supplier or tax number: 1–40 characters of letters, digits and
    /// <c>- / . _</c>, containing at least one digit, and not a date or a plain amount with decimals.
    /// </summary>
    public static string? Identifier(string text, int minimumDigits = 1)
    {
        var value = text.Trim().TrimStart('#', ':').TrimEnd(',', ';', ':');
        if (value.Length is 0 or > MaxIdentifierLength
            || value.Count(char.IsAsciiDigit) < minimumDigits
            || !value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '/' or '.' or '_')
            || !char.IsAsciiLetterOrDigit(value[0])
            || PlainDecimal().IsMatch(value)
            || Dates(value).Count > 0)
        {
            return null;
        }

        return value;
    }

    /// <summary>
    /// Dates in common unambiguous notations (ISO <c>2026-03-15</c>, <c>2026/03/15</c>, dotted day-first <c>15.03.2026</c>,
    /// month names <c>15 March 2026</c>, <c>15-Mar-2026</c>, <c>March 15, 2026</c>) and slash/dash numeric dates. Numeric
    /// day/month dates where both parts are ≤ 12 and differ (<c>03/04/2026</c>) return both interpretations. Two-digit years
    /// are read as 2000–2099.
    /// </summary>
    public static IReadOnlyList<DateOnly> Dates(string text)
    {
        var value = text.Trim().TrimEnd(',', ';');
        var results = new List<DateOnly>();

        if (IsoDate().Match(value) is { Success: true } iso)
        {
            Add(results, Number(iso, "y"), Number(iso, "m"), Number(iso, "d"));
            return results;
        }

        if (DottedDate().Match(value) is { Success: true } dotted)
        {
            Add(results, Year(dotted), Number(dotted, "m"), Number(dotted, "d"));
            return results;
        }

        if (NumericDate().Match(value) is { Success: true } numeric)
        {
            var first = Number(numeric, "a");
            var second = Number(numeric, "b");
            var year = Year(numeric);
            if (first > 12)
            {
                Add(results, year, second, first); // day/month
            }
            else if (second > 12 || first == second)
            {
                Add(results, year, first, second); // month/day (or both readings identical)
            }
            else
            {
                Add(results, year, second, first); // day/month
                Add(results, year, first, second); // month/day
            }

            return results;
        }

        if (DayMonthNameDate().Match(value) is { Success: true } dayFirst && Month(dayFirst.Groups["month"].Value) is { } month1)
        {
            Add(results, Year(dayFirst), month1, Number(dayFirst, "d"));
        }
        else if (MonthNameDayDate().Match(value) is { Success: true } monthFirst && Month(monthFirst.Groups["month"].Value) is { } month2)
        {
            Add(results, Year(monthFirst), month2, Number(monthFirst, "d"));
        }

        return results;
    }

    /// <summary>
    /// The day/month order that a numeric slash/dash date (<c>5/23/2026</c>) proves on its own: day first when its first
    /// part is above 12, month first when its second part is; null for other notations and for dates that fit both orders.
    /// </summary>
    public static (char Separator, NumericDateOrder Order)? ProvenNumericDateOrder(string text)
    {
        if (NumericDate().Match(text.Trim().TrimEnd(',', ';')) is not { Success: true } numeric)
        {
            return null;
        }

        var separator = numeric.Value[numeric.Groups["a"].Length];
        var (first, second) = (Number(numeric, "a"), Number(numeric, "b"));
        return first > 12 && second <= 12 ? (separator, NumericDateOrder.DayFirst)
            : second > 12 && first <= 12 ? (separator, NumericDateOrder.MonthFirst)
            : null;
    }

    /// <summary>
    /// For a numeric slash/dash date that fits both orders (<c>4/6/2026</c>): its separator and whether
    /// <paramref name="date"/> is the reading in <paramref name="order"/>. Null when the text is not such a date.
    /// </summary>
    public static (char Separator, bool Matches)? MatchesNumericDateOrder(string text, DateOnly date, NumericDateOrder order)
    {
        if (NumericDate().Match(text.Trim().TrimEnd(',', ';')) is not { Success: true } numeric)
        {
            return null;
        }

        var (first, second) = (Number(numeric, "a"), Number(numeric, "b"));
        if (first > 12 || second > 12 || first == second)
        {
            return null;
        }

        var month = order == NumericDateOrder.MonthFirst ? first : second;
        return (numeric.Value[numeric.Groups["a"].Length], date.Month == month);
    }

    /// <summary>
    /// Amount interpretations of one token. Accepts grouping by ',' '.' ''' or a thin/no-break space, decimal ',' or '.',
    /// a leading or trailing minus and accounting parentheses. A single separator followed by exactly three digits
    /// ("1,375", "1.375") is ambiguous (thousands vs decimals) and returns both values. Currency symbols are stripped and
    /// reported through <paramref name="symbol"/>.
    /// </summary>
    public static IReadOnlyList<decimal> Amounts(string token, out string? symbol)
    {
        symbol = null;
        var text = token.Trim();
        var negative = false;

        if (text.Length > 2 && text[0] == '(' && text[^1] == ')')
        {
            negative = true;
            text = text[1..^1];
        }

        (text, symbol) = StripSymbol(text);
        if (text.StartsWith('-'))
        {
            negative = !negative;
            text = text[1..];
        }
        else if (text.EndsWith('-'))
        {
            negative = !negative;
            text = text[..^1];
        }

        (text, var trailingSymbol) = StripSymbol(text);
        symbol ??= trailingSymbol;

        if (text.Length == 0 || !char.IsAsciiDigit(text[0]) || !char.IsAsciiDigit(text[^1])
            || !text.All(character => char.IsAsciiDigit(character) || character is '.' or ',' or '\'' or ' ' or ' ')
            || text.Count(char.IsAsciiDigit) > MaxAmountDigits)
        {
            return [];
        }

        var results = new List<decimal>();
        var separators = text.Where(character => !char.IsAsciiDigit(character)).Distinct().ToList();

        if (separators.Count == 0)
        {
            AddAmount(results, text, null, null, negative);
        }
        else if (separators.Count == 2 && separators.Contains('.') && separators.Contains(','))
        {
            var decimalSeparator = text.LastIndexOf('.') > text.LastIndexOf(',') ? '.' : ',';
            AddAmount(results, text, decimalSeparator, decimalSeparator == '.' ? ',' : '.', negative);
        }
        else if (separators.Count == 1)
        {
            var separator = separators[0];
            var count = text.Count(character => character == separator);
            var digitsAfter = text.Length - text.LastIndexOf(separator) - 1;
            if (separator is '\'' or ' ' or ' ' || count > 1)
            {
                AddAmount(results, text, null, separator, negative);
            }
            else if (digitsAfter == 3 && text.IndexOf(separator) <= 3 && text[0] != '0')
            {
                AddAmount(results, text, null, separator, negative); // thousands
                AddAmount(results, text, separator, null, negative); // decimals
            }
            else
            {
                AddAmount(results, text, separator, null, negative);
            }
        }
        else if (separators.Count == 2 && separators.Any(character => character is '\'' or ' ' or ' '))
        {
            var decimalSeparator = separators.First(character => character is '.' or ',');
            var groupSeparator = separators.First(character => character != decimalSeparator);
            AddAmount(results, text, decimalSeparator, groupSeparator, negative);
        }

        return results.Distinct().ToList();
    }

    /// <summary>A percentage token such as "19%", "(19%)" or "7.5 %" (skipped between a tax label and its amount).</summary>
    public static bool IsPercentage(string token) => PercentageToken().IsMatch(token.Trim());

    private static (string Text, string? Symbol) StripSymbol(string text)
    {
        foreach (var symbol in RegionalData.CurrencySymbols)
        {
            if (text.StartsWith(symbol, StringComparison.OrdinalIgnoreCase))
            {
                return (text[symbol.Length..].Trim(), text[..symbol.Length]);
            }

            if (text.EndsWith(symbol, StringComparison.OrdinalIgnoreCase))
            {
                return (text[..^symbol.Length].Trim(), text[^symbol.Length..]);
            }
        }

        // Track D: an ISO 4217 code glued to the number ("1.234,00EUR", "EUR1,234.00"); upper case only, so that
        // units and other letters are never mistaken for a currency.
        if (GluedLeadingCode().Match(text) is { Success: true } leading && RegionalData.Currency(leading.Groups["code"].Value) is not null)
        {
            return (text[3..].Trim(), leading.Groups["code"].Value);
        }

        if (GluedTrailingCode().Match(text) is { Success: true } trailing && RegionalData.Currency(trailing.Groups["code"].Value) is not null)
        {
            return (text[..^3].Trim(), trailing.Groups["code"].Value);
        }

        return (text, null);
    }

    /// <summary>
    /// Track D: the decimal separator that a number in <paramref name="text"/> proves on its own: the later separator when
    /// both '.' and ',' occur ("1.234,56" → ','), the other one when a separator repeats ("1,234,567" → '.'), or a single
    /// separator not followed by exactly three digits ("458,58", "12.74000" → itself). Null when the text proves nothing
    /// ("1,375") or its numbers contradict each other.
    /// </summary>
    public static char? ProvenDecimalSeparator(string text)
    {
        var proofs = new HashSet<char>();
        foreach (Match number in NumberToken().Matches(text))
        {
            var value = number.Value;
            var separators = value.Where(character => character is '.' or ',').Distinct().ToList();
            if (separators.Count == 2)
            {
                proofs.Add(value.LastIndexOf('.') > value.LastIndexOf(',') ? '.' : ',');
            }
            else if (separators.Count == 1)
            {
                var separator = separators[0];
                var digitsBefore = value.IndexOf(separator);
                var digitsAfter = value.Length - value.LastIndexOf(separator) - 1;
                if (value.Count(character => character == separator) > 1)
                {
                    proofs.Add(separator == '.' ? ',' : '.');
                }
                else if (digitsAfter != 3 || digitsBefore > 3 || value[0] == '0')
                {
                    proofs.Add(separator);
                }
            }
        }

        return proofs.Count == 1 ? proofs.First() : null;
    }

    /// <summary>
    /// Track D: for a text with a number that fits both readings ("1,375": 1375 or 1.375), its separator and whether
    /// <paramref name="amount"/> is the reading with that separator as the decimal separator. Null otherwise.
    /// </summary>
    public static (char Separator, bool IsDecimalReading)? AmbiguousAmountReading(string text, decimal amount)
    {
        var matches = AmbiguousNumberToken().Matches(text);
        if (matches.Count != 1)
        {
            return null;
        }

        var match = matches[0];
        var whole = int.Parse(match.Groups["a"].Value, CultureInfo.InvariantCulture);
        var part = int.Parse(match.Groups["b"].Value, CultureInfo.InvariantCulture);
        var separator = match.Groups["s"].Value[0];
        var value = Math.Abs(amount);
        return value == whole + (part / 1000m) ? (separator, true)
            : value == (whole * 1000m) + part ? (separator, false)
            : null;
    }

    private static void AddAmount(List<decimal> results, string text, char? decimalSeparator, char? groupSeparator, bool negative)
    {
        var integerPart = text;
        var fraction = string.Empty;
        if (decimalSeparator is { } separator)
        {
            var position = text.LastIndexOf(separator);
            integerPart = text[..position];
            fraction = text[(position + 1)..];
            if (fraction.Length == 0 || !fraction.All(char.IsAsciiDigit))
            {
                return;
            }
        }

        if (groupSeparator is { } group)
        {
            var groups = integerPart.Split(group);
            if (groups[0].Length is 0 or > 3 || groups.Skip(1).Any(part => part.Length != 3))
            {
                return;
            }

            integerPart = string.Concat(groups);
        }

        if (!integerPart.All(char.IsAsciiDigit) || integerPart.Length == 0)
        {
            return;
        }

        var invariant = fraction.Length > 0 ? $"{integerPart}.{fraction}" : integerPart;
        if (decimal.TryParse(invariant, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
        {
            results.Add(negative ? -amount : amount);
        }
    }

    private static void Add(List<DateOnly> results, int year, int month, int day)
    {
        if (year is >= 1900 and <= 2199 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
        {
            var date = new DateOnly(year, month, day);
            if (!results.Contains(date))
            {
                results.Add(date);
            }
        }
    }

    private static int Number(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static int Year(Match match)
    {
        var year = Number(match, "y");
        return match.Groups["y"].Value.Length == 2 ? 2000 + year : year;
    }

    private static int? Month(string text)
    {
        var name = text.TrimEnd('.').ToLower(CultureInfo.InvariantCulture);
        if (name.Length < 3)
        {
            return null;
        }

        var index = Array.FindIndex(MonthNames, month => month == name || (name.Length <= 4 && month.StartsWith(name, StringComparison.Ordinal)));
        return index >= 0 ? index + 1 : null;
    }

    [GeneratedRegex(@"^(?<y>\d{4})[-/.](?<m>\d{1,2})[-/.](?<d>\d{1,2})$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"^(?<d>\d{1,2})\.(?<m>\d{1,2})\.(?<y>\d{4}|\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex DottedDate();

    [GeneratedRegex(@"^(?<a>\d{1,2})[/-](?<b>\d{1,2})[/-](?<y>\d{4}|\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericDate();

    [GeneratedRegex(@"^(?<d>\d{1,2})(st|nd|rd|th)?[\s-](?<month>[A-Za-z]{3,9}\.?)[\s-],?\s?(?<y>\d{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex DayMonthNameDate();

    [GeneratedRegex(@"^(?<month>[A-Za-z]{3,9}\.?)\s(?<d>\d{1,2})(st|nd|rd|th)?,?\s(?<y>\d{4})$", RegexOptions.CultureInvariant)]
    private static partial Regex MonthNameDayDate();

    [GeneratedRegex(@"^\(?\d{1,2}([.,]\d{1,3})?\s?%\)?$", RegexOptions.CultureInvariant)]
    private static partial Regex PercentageToken();

    [GeneratedRegex(@"^(?<code>[A-Z]{3})(?=[\d(-])", RegexOptions.CultureInvariant)]
    private static partial Regex GluedLeadingCode();

    [GeneratedRegex(@"(?<=[\d)-])(?<code>[A-Z]{3})$", RegexOptions.CultureInvariant)]
    private static partial Regex GluedTrailingCode();

    /// <summary>A number with optional '.'/',' separators (no spaces), not part of a longer digit/separator run.</summary>
    [GeneratedRegex(@"(?<![\d.,])\d+(?:[.,]\d+)*(?![\d.,]*\d)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberToken();

    /// <summary>"1,375" / "1.375": 1–3 digits (not starting with 0), one separator, exactly three digits, nothing else numeric.</summary>
    [GeneratedRegex(@"(?<![\d.,])(?<a>[1-9]\d{0,2})(?<s>[.,])(?<b>\d{3})(?![\d.,]*\d)", RegexOptions.CultureInvariant)]
    private static partial Regex AmbiguousNumberToken();

    [GeneratedRegex(@"^\d+[.,]\d{1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainDecimal();
}

/// <summary>
/// Country and currency reference data derived from the .NET globalisation data (no hard-coded customer data).
/// </summary>
internal static class RegionalData
{
    /// <summary>
    /// Symbols stripped from amounts (matched case-insensitively, so "zł", "ZŁ" and "Zł" are the same symbol); only
    /// unambiguous ones map to a currency (see <see cref="CurrencyForSymbol"/>). Longer symbols precede their suffixes
    /// ("US$" before "$").
    /// </summary>
    public static readonly string[] CurrencySymbols =
        ["€", "£", "₹", "US$", "CA$", "AU$", "NZ$", "HK$", "C$", "A$", "S$", "R$", "$", "¥", "₩", "zł", "Kč", "₺", "₪", "₽", "₴"];

    /// <summary>Whether <paramref name="text"/> is exactly one of <see cref="CurrencySymbols"/> (case-insensitive).</summary>
    public static bool IsCurrencySymbol(string text) => CurrencySymbols.Contains(text, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Countries = BuildCountries();
    private static readonly HashSet<string> CurrencyCodes = BuildCurrencies();

    /// <summary>
    /// The ISO 3166-1 alpha-2 code for a country name ("Germany", "United States") or alpha-3 code ("DEU", "USA"), or
    /// common aliases ("UK", "U.S.A."). Two-letter codes are not accepted on their own (they clash with state codes).
    /// </summary>
    public static string? CountryCode(string text)
    {
        var key = HeaderLayout.Normalize(text).Replace(" ", string.Empty, StringComparison.Ordinal);
        return Countries.TryGetValue(key, out var code) ? code : null;
    }

    /// <summary>A known ISO 4217 code (from .NET region data), case-insensitive.</summary>
    public static CurrencyCode? Currency(string text)
    {
        var value = text.Trim().TrimEnd(',', ';', ':');
        return value.Length == 3 && CurrencyCodes.Contains(value.ToUpperInvariant()) ? CurrencyCode.Create(value) : null;
    }

    /// <summary>
    /// Currency for a symbol when it is unambiguous: € → EUR, £ → GBP, ₹ → INR, US$ → USD, zł → PLN (any letter case).
    /// "$", "¥" and others are used by several currencies and are therefore not mapped (the amount keeps no currency
    /// rather than a guessed one).
    /// </summary>
    public static CurrencyCode? CurrencyForSymbol(string? symbol) => symbol is not null && Currency(symbol) is { } code ? code : symbol?.Trim().ToUpperInvariant() switch
    {
        "€" => CurrencyCode.Create("EUR"),
        "£" => CurrencyCode.Create("GBP"),
        "₹" => CurrencyCode.Create("INR"),
        "US$" => CurrencyCode.Create("USD"),
        "ZŁ" => CurrencyCode.Create("PLN"),

        // Track D: further symbols that name exactly one currency.
        "CA$" or "C$" => CurrencyCode.Create("CAD"),
        "AU$" or "A$" => CurrencyCode.Create("AUD"),
        "NZ$" => CurrencyCode.Create("NZD"),
        "HK$" => CurrencyCode.Create("HKD"),
        "S$" => CurrencyCode.Create("SGD"),
        "R$" => CurrencyCode.Create("BRL"),
        "KČ" => CurrencyCode.Create("CZK"),
        "₺" => CurrencyCode.Create("TRY"),
        "₪" => CurrencyCode.Create("ILS"),
        "₽" => CurrencyCode.Create("RUB"),
        "₴" => CurrencyCode.Create("UAH"),
        _ => null,
    };

    private static Dictionary<string, string> BuildCountries()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            RegionInfo region;
            try
            {
                region = new RegionInfo(culture.Name);
            }
            catch (ArgumentException)
            {
                continue;
            }

            var code = region.TwoLetterISORegionName;
            if (code.Length != 2 || !code.All(char.IsAsciiLetter))
            {
                continue;
            }

            foreach (var name in new[] { region.EnglishName, region.ThreeLetterISORegionName })
            {
                var key = HeaderLayout.Normalize(name).Replace(" ", string.Empty, StringComparison.Ordinal);
                if (key.Length >= 3)
                {
                    map.TryAdd(key, code.ToUpperInvariant());
                }
            }
        }

        // Common aliases; "uk" is the only two-letter key (unambiguous as a country line).
        foreach (var (alias, code) in new[] { ("usa", "US"), ("unitedstatesofamerica", "US"), ("uk", "GB"), ("greatbritain", "GB"), ("england", "GB") })
        {
            map.TryAdd(alias, code);
        }

        return map;
    }

    private static HashSet<string> BuildCurrencies()
    {
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var culture in CultureInfo.GetCultures(CultureTypes.SpecificCultures))
        {
            try
            {
                var symbol = new RegionInfo(culture.Name).ISOCurrencySymbol;
                if (symbol.Length == 3 && symbol.All(char.IsAsciiLetter))
                {
                    codes.Add(symbol.ToUpperInvariant());
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return codes;
    }
}
