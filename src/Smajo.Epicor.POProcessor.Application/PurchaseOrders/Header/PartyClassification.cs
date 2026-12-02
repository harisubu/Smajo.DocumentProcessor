using System.Globalization;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>Party roles: the prefixes of the party field paths (<c>supplier.name</c>, <c>buyerContact.phone</c> …).</summary>
internal static class PartyRoles
{
    public const string Supplier = "supplier";
    public const string Buyer = "buyer";
    public const string BuyerContact = "buyerContact";
}

/// <summary>
/// Decides whether a "Buyer" label names the buying organisation or the purchasing agent (a person), from the block
/// under the label. ERP forms print "Buyer: Jane Doe" for the agent; other forms print a "Buyer:" block with the buying
/// company and its address.
/// </summary>
/// <remarks>
/// Rules, in order (contact lines such as phone, e-mail or tax id are excluded before classifying):
/// <list type="number">
/// <item>Two or more name/address lines → organisation (a person is not printed with an address block).</item>
/// <item>One line ending in a recognised legal form (<see cref="LegalForms"/>, e.g. "GmbH", "Sp. z o.o.") → organisation.</item>
/// <item>One line otherwise → contact person.</item>
/// <item>No name line at all → organisation (unchanged behaviour: nothing is classified as a person without a name).</item>
/// </list>
/// The organisation is never inferred from a letterhead, the supplier or the ship-to block.
/// </remarks>
internal static class BuyerClassification
{
    public static string Role(IReadOnlyList<IReadOnlyList<LayoutWord>> contentLines)
    {
        if (contentLines.Count != 1)
        {
            return PartyRoles.Buyer;
        }

        return LegalForms.EndsWithLegalForm(HeaderCandidates.Join(contentLines[0])) ? PartyRoles.Buyer : PartyRoles.BuyerContact;
    }
}

/// <summary>
/// The central vocabulary of company legal forms used to recognise an organisation name. Matching is on whole trailing
/// words, ignoring case, '.' and ',' and the spacing inside the form ("Sp. z o.o." = "Sp.z o.o." = "SP Z OO"), so a
/// form never matches inside a word ("Ltd" does not match "Altd").
/// </summary>
/// <remarks>
/// Deliberately conservative: a form must end the name. Forms that are also common words or surnames are not listed
/// (for example "Co" alone; "&amp; Co" is). Extend the list here; do not add customer-specific names.
/// </remarks>
internal static class LegalForms
{
    /// <summary>Supported legal forms, grouped by jurisdiction.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        // Germany, Austria, Switzerland
        "GmbH", "mbH", "AG", "KG", "OHG", "UG", "e.K.", "KGaA", "SE",

        // United Kingdom, Ireland, India, Australia
        "Ltd", "Limited", "PLC", "LLP", "Pty Ltd", "Pvt Ltd",

        // United States, Canada
        "Inc", "Incorporated", "Corp", "Corporation", "LLC", "L.L.C.", "LP", "& Co", "Company",

        // Poland
        "Sp. z o.o.", "S.A.", "Sp. j.", "Sp. k.", "S.K.A.", "Sp. p.",

        // France, Belgium, Luxembourg
        "SAS", "SARL", "SNC", "EURL", "BVBA", "SRL",

        // Italy, Spain, Portugal
        "S.p.A.", "S.r.l.", "S.L.", "Lda",

        // Netherlands
        "B.V.", "N.V.",

        // Nordic countries
        "AB", "A/S", "ApS", "ASA", "Oy", "Oyj",

        // Czech Republic, Slovakia, Hungary, Romania
        "s.r.o.", "a.s.", "Kft", "Zrt", "Nyrt",
    ];

    /// <summary>Each form as its joined key (lower case, without spaces, '.' and ','), with its word count.</summary>
    private static readonly (string Key, int MaxWords)[] Keys = All
        .Select(form => (Key(form), Tokens(form).Length))
        .ToArray();

    /// <summary>True when the last words of <paramref name="name"/> form a recognised legal form.</summary>
    public static bool EndsWithLegalForm(string name)
    {
        var tokens = Tokens(name);
        foreach (var (key, maxWords) in Keys)
        {
            // The form may be written with fewer spaces than in the list ("Sp.z o.o."), never with more words.
            for (var count = 1; count <= Math.Min(maxWords, tokens.Length); count++)
            {
                if (string.Concat(tokens[^count..]) == key)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string Key(string text) => string.Concat(Tokens(text));

    private static string[] Tokens(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => new string(token.Where(character => character is not ('.' or ',')).ToArray()).ToLower(CultureInfo.InvariantCulture))
            .Where(token => token.Length > 0)
            .ToArray();
}
