using System.Text.RegularExpressions;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>Base class for header strategies that work on label occurrences. Strategies are stateless and offline.</summary>
public abstract class HeaderStrategyBase : IFieldExtractionStrategy
{
    protected HeaderStrategyBase(string id)
    {
        Id = new ExtractionStrategyId(id);
    }

    public ExtractionStrategyId Id { get; }

    public Task<IReadOnlyList<FieldCandidate>> ProposeCandidatesAsync(PurchaseOrderExtractionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();
        var candidates = new List<FieldCandidate>();
        foreach (var occurrence in LabelValueFinder.FindLabels(context))
        {
            cancellationToken.ThrowIfCancellationRequested();
            Propose(context, occurrence, candidates);
        }

        // A filled-in form never prints its placeholders; an unfilled one ("[Company Name]") has no value there.
        candidates.RemoveAll(candidate => HeaderValueParsers.IsPlaceholder(candidate.RawText));
        return Task.FromResult<IReadOnlyList<FieldCandidate>>(candidates);
    }

    private protected abstract void Propose(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates);

    private protected FieldCandidate Candidate(
        PurchaseOrderExtractionContext context, FieldPath field, FieldValue value, LocatedValue located, IReadOnlyList<LayoutWord> words, string rawText) =>
        HeaderCandidates.Create(context, field, value, located.PageNumber, words, HeaderCandidates.Rule(Id, located.Position), rawText);

    /// <summary>Words of the value, skipping leading separator tokens such as ":" "#" "-".</summary>
    private protected static IReadOnlyList<LayoutWord> ValueWords(LocatedValue located) =>
        located.Words.SkipWhile(word => word.Text.Trim() is ":" or "#" or "-" or "–" or "=").ToList();

    /// <summary>The value words cut at the first wide horizontal gap (for free-text values).</summary>
    private protected static IReadOnlyList<LayoutWord> UntilGap(IReadOnlyList<LayoutWord> words, double lineHeight)
    {
        var result = new List<LayoutWord>();
        foreach (var word in words)
        {
            if (result.Count > 0 && word.Left - result[^1].Right > 2 * lineHeight)
            {
                break;
            }

            result.Add(word);
        }

        return result;
    }
}

/// <summary>
/// <c>header.identification</c>: purchase order number and revision number from their labels
/// ("PO Number", "Purchase Order No", "Order Reference", "PO#", "Revision", "Rev." …), with the value to the right of,
/// glued to, or below the label. Values must look like identifiers (contain a digit; not a date or plain decimal).
/// </summary>
public sealed class HeaderIdentificationStrategy() : HeaderStrategyBase("header.identification")
{
    private protected override void Propose(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates)
    {
        if (occurrence.Match.Label is not (HeaderLabel.PurchaseOrderNumber or HeaderLabel.RevisionNumber) || LabelValueFinder.Locate(occurrence) is not { } located)
        {
            return;
        }

        var words = ValueWords(located);
        var text = located.AttachedText ?? words.FirstOrDefault()?.Text;
        if (text is null)
        {
            return;
        }

        var evidenceWords = located.AttachedText is null ? words.Take(1).ToList() : located.Words;
        if (occurrence.Match.Label == HeaderLabel.PurchaseOrderNumber && HeaderValueParsers.Identifier(text) is { } number)
        {
            candidates.Add(Candidate(context, PurchaseOrderFields.PurchaseOrderNumber, FieldValue.FromText(number), located, evidenceWords, number));
        }
        else if (occurrence.Match.Label == HeaderLabel.RevisionNumber && Revision(text) is { } revision)
        {
            candidates.Add(Candidate(context, PurchaseOrderFields.RevisionNumber, FieldValue.FromText(revision), located, evidenceWords, revision));
        }
    }

    /// <summary>A revision is an identifier or one or two letters ("A", "B1", "3").</summary>
    private static string? Revision(string text)
    {
        var value = text.Trim().TrimEnd(',', ';');
        return value.Length is >= 1 and <= 2 && value.All(char.IsAsciiLetter) ? value : HeaderValueParsers.Identifier(value) is { Length: <= 10 } id ? id : null;
    }
}

/// <summary>
/// <c>header.dates</c>: order date, requested delivery date and expected delivery date from their labels. Accepts ISO,
/// dotted, slash/dash and month-name notations (one to three words). Ambiguous day/month dates produce one candidate
/// per interpretation; impossible dates (31.02.2026) produce none.
/// </summary>
public sealed class HeaderDateStrategy() : HeaderStrategyBase("header.dates")
{
    private protected override void Propose(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates)
    {
        var field = occurrence.Match.Label switch
        {
            HeaderLabel.OrderDate => PurchaseOrderFields.OrderDate,
            HeaderLabel.RequestedDeliveryDate => PurchaseOrderFields.RequestedDeliveryDate,
            HeaderLabel.ExpectedDeliveryDate => PurchaseOrderFields.ExpectedDeliveryDate,
            HeaderLabel.RevisionDate => PurchaseOrderFields.RevisionDate, // Track F
            _ => null,
        };

        if (field is null || LabelValueFinder.Locate(occurrence) is not { } located)
        {
            return;
        }

        if (located.AttachedText is { } attached)
        {
            foreach (var date in HeaderValueParsers.Dates(attached))
            {
                candidates.Add(Candidate(context, field, FieldValue.FromDate(date), located, located.Words, attached));
            }

            return;
        }

        var words = ValueWords(located);
        for (var count = Math.Min(3, words.Count); count >= 1; count--)
        {
            var part = words.Take(count).ToList();
            var text = HeaderCandidates.Join(part);
            var dates = HeaderValueParsers.Dates(text);
            if (dates.Count == 0)
            {
                continue;
            }

            foreach (var date in dates)
            {
                candidates.Add(Candidate(context, field, FieldValue.FromDate(date), located, part, text));
            }

            return;
        }
    }
}

/// <summary><c>header.terms</c>: payment terms and delivery terms / Incoterms as printed (text up to a wide gap).</summary>
public sealed class HeaderTermsStrategy() : HeaderStrategyBase("header.terms")
{
    private const int MaxLength = 150;

    private protected override void Propose(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates)
    {
        var field = occurrence.Match.Label switch
        {
            HeaderLabel.PaymentTerms => PurchaseOrderFields.PaymentTerms,
            HeaderLabel.DeliveryTerms => PurchaseOrderFields.DeliveryTerms,
            HeaderLabel.ShippingMethod => PurchaseOrderFields.ShippingMethod, // Track F
            _ => null,
        };

        if (field is null || LabelValueFinder.Locate(occurrence) is not { } located)
        {
            return;
        }

        var height = occurrence.Line.Height;
        List<LayoutWord> words;
        string text;
        double valueLeft;
        if (located.AttachedText is { } attached)
        {
            // Track F: a glued value ("Via:Ground BestRate") continues with the following words of its segment.
            var labelWord = occurrence.Line.Words[occurrence.Match.End - 1];
            var following = occurrence.Line.Words.Skip(occurrence.Match.End)
                .TakeWhile((word, offset) => HeaderLabels.MatchAt(occurrence.Line, occurrence.Match.End + offset) is null or { Label: HeaderLabel.Ignored })
                .ToList();
            var rest = UntilGap([labelWord, .. following], height).Skip(1).ToList();
            words = [labelWord, .. rest];
            text = rest.Count == 0 ? attached : $"{attached} {HeaderCandidates.Join(rest)}";
            valueLeft = labelWord.Left + (labelWord.Word.Width * (labelWord.Text.Length - attached.Length) / Math.Max(labelWord.Text.Length, 1));
        }
        else
        {
            words = [.. UntilGap(ValueWords(located), height)];
            text = HeaderCandidates.Join(words);
            valueLeft = words.Count > 0 ? words[0].Left : 0;
        }

        if (words.Count > 0 && located.Position == ValuePosition.Right && WrappedContinuation(occurrence, valueLeft, words[^1].Right) is { } more)
        {
            words.AddRange(more);
            text = $"{text} {HeaderCandidates.Join(more)}";
        }

        if (words.Count > 0 && text.Length <= MaxLength && text.Any(char.IsLetterOrDigit))
        {
            candidates.Add(Candidate(context, field, FieldValue.FromText(text), located, words, text));
        }
    }

    /// <summary>
    /// Track F: a value that overflows onto a tightly spaced extra line ("Domestic Postal" / "consignment" on ERP forms):
    /// the next line, at most one line height below the value line, whose words all lie within the value's column
    /// (±1 line height) and which holds no label. Ordinary next lines (further apart, or wider) are never appended.
    /// </summary>
    private static IReadOnlyList<LayoutWord>? WrappedContinuation(LabelOccurrence occurrence, double valueLeft, double valueRight)
    {
        var height = occurrence.Line.Height;
        if (occurrence.LineIndex + 1 >= occurrence.Lines.Count)
        {
            return null;
        }

        var next = occurrence.Lines[occurrence.LineIndex + 1];
        var inColumn = next.Words.All(word => word.Left >= valueLeft - height && word.Right <= valueRight + height);
        return occurrence.Line.Bottom - next.Top <= height && next.Top < occurrence.Line.Bottom && inColumn
            && HeaderLabels.Find(next).All(match => match.Label == HeaderLabel.Ignored)
                ? next.Words
                : null;
    }
}

/// <summary><c>header.currency</c>: the document currency from a "Currency" label (ISO 4217 code or €/£/₹).</summary>
public sealed class HeaderCurrencyStrategy() : HeaderStrategyBase("header.currency")
{
    private protected override void Propose(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates)
    {
        if (occurrence.Match.Label != HeaderLabel.Currency || LabelValueFinder.Locate(occurrence) is not { } located)
        {
            return;
        }

        var words = ValueWords(located);
        var text = located.AttachedText ?? words.FirstOrDefault()?.Text;
        var currency = text is null ? null : RegionalData.Currency(text) ?? RegionalData.CurrencyForSymbol(text.Trim());
        if (currency is not null)
        {
            candidates.Add(Candidate(context, PurchaseOrderFields.Currency, FieldValue.FromCurrency(currency), located,
                located.AttachedText is null ? words.Take(1).ToList() : located.Words, text!));
        }
    }
}

/// <summary>
/// <c>header.amounts</c>: subtotal, discount, tax, freight, other charges and grand total from their labels, with the
/// amount on the same line to the right. Between label and amount only currency codes/symbols, percentages ("19%")
/// and separators are allowed; a line with further amounts after the first (a table row) is rejected. Amounts keep
/// their exact decimal value; the currency is taken only from an adjacent ISO code or an unambiguous symbol.
/// </summary>
public sealed class HeaderAmountStrategy() : HeaderStrategyBase("header.amounts")
{
    private const int MaxTokensBeforeAmount = 4;

    private protected override void Propose(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates)
    {
        var field = occurrence.Match.Label switch
        {
            HeaderLabel.Subtotal => PurchaseOrderFields.Subtotal,
            HeaderLabel.DiscountAmount => PurchaseOrderFields.DiscountAmount,
            HeaderLabel.TaxAmount => PurchaseOrderFields.TaxAmount,
            HeaderLabel.FreightAmount => PurchaseOrderFields.FreightAmount,
            HeaderLabel.OtherCharges => PurchaseOrderFields.OtherCharges,
            HeaderLabel.GrandTotal => PurchaseOrderFields.GrandTotal,
            _ => null,
        };

        if (field is null || LabelValueFinder.Locate(occurrence) is not { Position: ValuePosition.Right } located)
        {
            return;
        }

        if (located.AttachedText is { } attached)
        {
            var attachedAmounts = HeaderValueParsers.Amounts(attached, out var attachedSymbol);
            var attachedCurrency = RegionalData.CurrencyForSymbol(attachedSymbol);
            foreach (var amount in attachedAmounts)
            {
                candidates.Add(Candidate(context, field, FieldValue.FromMoney(new Money(amount, attachedCurrency)), located, located.Words, attached));
            }

            if (attachedAmounts.Count > 0 && attachedCurrency is not null)
            {
                candidates.Add(Candidate(context, PurchaseOrderFields.Currency, FieldValue.FromCurrency(attachedCurrency), located, located.Words, attached));
            }

            return;
        }

        var words = ValueWords(located);
        CurrencyCode? currency = null;
        LayoutWord? currencyWord = null;
        var used = new List<LayoutWord>();

        // The first explicit currency (ISO code or unambiguous symbol) and the word that carries it.
        void NoteCurrency(CurrencyCode? code, LayoutWord word)
        {
            if (currency is null && code is not null)
            {
                currency = code;
                currencyWord = word;
            }
        }

        for (var index = 0; index < words.Count && index <= MaxTokensBeforeAmount; index++)
        {
            var text = words[index].Text;
            if (HeaderValueParsers.IsPercentage(text) || text is "(" or ")" or ":")
            {
                continue;
            }

            if (CurrencyToken(text, out var code))
            {
                NoteCurrency(code, words[index]);
                used.Add(words[index]);
                continue;
            }

            var amounts = HeaderValueParsers.Amounts(text, out var symbol);
            if (amounts.Count == 0)
            {
                return; // unrelated word between label and amount ("Total Qty 350", "Freight charge")
            }

            used.Add(words[index]);
            if (index + 1 < words.Count && CurrencyToken(words[index + 1].Text, out var trailing))
            {
                NoteCurrency(trailing, words[index + 1]);
                used.Add(words[index + 1]);
            }

            if (words.Skip(index + 1).Any(word => HeaderValueParsers.Amounts(word.Text, out _).Count > 0))
            {
                return; // several amounts on the line: a table row, not a header total
            }

            NoteCurrency(RegionalData.CurrencyForSymbol(symbol), words[index]);
            var raw = HeaderCandidates.Join(used);
            foreach (var amount in amounts)
            {
                candidates.Add(Candidate(context, field, FieldValue.FromMoney(new Money(amount, currency)), located, used, raw));
            }

            // A printed currency on a header amount is evidence of the document currency (never inferred from a country).
            if (currency is not null && currencyWord is not null)
            {
                candidates.Add(Candidate(context, PurchaseOrderFields.Currency, FieldValue.FromCurrency(currency), located, [currencyWord], currencyWord.Text));
            }

            return;
        }
    }

    /// <summary>
    /// A standalone currency token: an ISO code ("EUR", "PLN") or a symbol ("€", "zł", "$"), ignoring surrounding
    /// punctuation ("zł.", "(PLN)"). Symbols map to a currency only when unambiguous; "$" is recognised as a currency
    /// token but leaves the currency unknown.
    /// </summary>
    private static bool CurrencyToken(string text, out CurrencyCode? currency)
    {
        var value = text.Trim().Trim('(', ')').TrimEnd('.', ',', ';', ':');
        currency = value.Length == 0 ? null : RegionalData.Currency(value);
        if (currency is not null)
        {
            return true;
        }

        if (value.Length > 0 && RegionalData.IsCurrencySymbol(value))
        {
            currency = RegionalData.CurrencyForSymbol(value);
            return true;
        }

        return false;
    }
}

/// <summary>
/// <c>header.parties</c>: supplier and buyer (name, address with country, e-mail, phone, tax registration id) from the
/// block under a "Supplier"/"Vendor"/"Buyer"/"Customer" label; bill-to, ship-to and delivery addresses from their blocks;
/// supplier/customer numbers from their labels anywhere. Block labels must start their line or a column (wide gap before them), or end with ':'.
/// A "Buyer" label is the buying organisation or the purchasing agent (<c>buyerContact</c>) by
/// <see cref="BuyerClassification"/>; "Purchasing Agent", "Buyer Contact" and "Contact Person" are always the agent.
/// Parties are never inferred from unlabelled letterheads, and the buyer is never inferred from the supplier or ship-to.
/// </summary>
public sealed partial class HeaderPartyStrategy() : HeaderStrategyBase("header.parties")
{
    private const int MinimumPhoneDigits = 6;
    private const int MinimumTaxIdDigits = 4;

    private protected override void Propose(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates)
    {
        switch (occurrence.Match.Label)
        {
            case HeaderLabel.SupplierNumber or HeaderLabel.BuyerNumber:
                ProposeExternalId(context, occurrence, candidates);
                return;
            case HeaderLabel.Supplier or HeaderLabel.Buyer or HeaderLabel.BuyerOrContact or HeaderLabel.BuyerContact
                or HeaderLabel.BillTo or HeaderLabel.ShipTo or HeaderLabel.DeliverTo
                when occurrence.Match.HasColon || LabelValueFinder.StartsColumn(occurrence):
                ProposeBlock(context, occurrence, candidates);
                return;
            default:
                return;
        }
    }

    private void ProposeExternalId(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates)
    {
        if (LabelValueFinder.Locate(occurrence) is not { } located)
        {
            return;
        }

        var words = ValueWords(located);
        var text = located.AttachedText ?? words.FirstOrDefault()?.Text;
        if (text is not null && HeaderValueParsers.Identifier(text) is { } id)
        {
            var field = FieldPath.Parse(occurrence.Match.Label == HeaderLabel.SupplierNumber ? "supplier.externalId" : "buyer.externalId");
            candidates.Add(Candidate(context, field, FieldValue.FromText(id), located, located.AttachedText is null ? words.Take(1).ToList() : located.Words, id));
        }
    }

    private void ProposeBlock(PurchaseOrderExtractionContext context, LabelOccurrence occurrence, List<FieldCandidate> candidates)
    {
        var lines = LabelValueFinder.Block(occurrence);
        if (lines.Count == 0)
        {
            return;
        }

        var role = occurrence.Match.Label switch
        {
            HeaderLabel.Supplier => PartyRoles.Supplier,
            HeaderLabel.Buyer => PartyRoles.Buyer,
            HeaderLabel.BuyerContact => PartyRoles.BuyerContact,

            // "Buyer": organisation or purchasing agent, decided from the block's name/address lines (contact lines
            // such as phone and e-mail do not count). With role null, TryContactLine only classifies.
            HeaderLabel.BuyerOrContact => BuyerClassification.Role(lines.Where(line => !TryContactLine(context, occurrence, line, null, candidates)).ToList()),
            _ => null,
        };

        var content = new List<IReadOnlyList<LayoutWord>>();
        foreach (var line in lines)
        {
            if (HeaderValueParsers.IsPlaceholder(HeaderCandidates.Join(line)))
            {
                continue; // template placeholder line ("[Street Address]"): no value
            }

            if (!TryContactLine(context, occurrence, line, role, candidates))
            {
                content.Add(line);
            }
        }

        if (role is null)
        {
            var field = occurrence.Match.Label switch
            {
                HeaderLabel.BillTo => PurchaseOrderFields.BillToAddress,
                HeaderLabel.ShipTo => PurchaseOrderFields.ShipToAddress,
                _ => PurchaseOrderFields.DeliveryAddress,
            };
            ProposeAddress(context, occurrence, field, content, candidates);
            return;
        }

        if (content.Count == 0 || !content[0].Any(word => word.Text.Any(char.IsLetter)))
        {
            return;
        }

        var nameText = HeaderCandidates.Join(content[0]);
        var nameValue = new LocatedValue(occurrence, content[0], ValuePosition.Block);
        candidates.Add(Candidate(context, FieldPath.Parse($"{role}.name"), FieldValue.FromText(nameText), nameValue, content[0], nameText));
        if (role == PartyRoles.BuyerContact)
        {
            return; // a contact person has a name, e-mail and phone only; never an address
        }

        ProposeAddress(context, occurrence, FieldPath.Parse($"{role}.address"), content.Skip(1).ToList(), candidates);
    }

    private void ProposeAddress(
        PurchaseOrderExtractionContext context, LabelOccurrence occurrence, FieldPath field, IReadOnlyList<IReadOnlyList<LayoutWord>> lines, List<FieldCandidate> candidates)
    {
        if (lines.Count == 0)
        {
            return;
        }

        var texts = lines.Select(HeaderCandidates.Join).ToList();
        string? country = null;
        string? countryCode = null;
        var addressLines = texts.ToList();

        if (RegionalData.CountryCode(texts[^1]) is { } wholeLine)
        {
            (country, countryCode) = (texts[^1], wholeLine);
            addressLines.RemoveAt(addressLines.Count - 1);
        }
        else if (texts[^1].LastIndexOf(',') is var comma and > 0 && RegionalData.CountryCode(texts[^1][(comma + 1)..]) is { } segment)
        {
            (country, countryCode) = (texts[^1][(comma + 1)..].Trim(), segment);
        }

        var address = new PostalAddress(originalText: string.Join('\n', texts), lines: addressLines, country: country, countryCode: countryCode);
        var words = lines.SelectMany(line => line).ToList();
        var located = new LocatedValue(occurrence, words, ValuePosition.Block);
        candidates.Add(Candidate(context, field, FieldValue.FromAddress(address), located, words, address.OriginalText!));
    }

    /// <summary>Handles e-mail, phone and tax-id lines of a party block; returns false for name/address lines.</summary>
    private bool TryContactLine(
        PurchaseOrderExtractionContext context, LabelOccurrence occurrence, IReadOnlyList<LayoutWord> words, string? role, List<FieldCandidate> candidates)
    {
        var line = new LayoutLine(occurrence.PageNumber, words);
        var label = HeaderLabels.MatchAt(line, 0);
        var valueWords = label is null ? words : words.Skip(label.End).SkipWhile(word => word.Text.Trim() is ":" or "-").ToList();
        var attached = label?.AttachedValue;

        var email = words.FirstOrDefault(word => EmailPattern().IsMatch(word.Text.Trim().TrimEnd(',', ';')));
        if (email is not null && (label is null || label.Label == HeaderLabel.Email))
        {
            Add(role, "email", email.Text.Trim().TrimEnd(',', ';'), [email]);
            return true;
        }

        if (label?.Label == HeaderLabel.Phone)
        {
            var text = attached ?? HeaderCandidates.Join(valueWords);
            if (text.Count(char.IsAsciiDigit) >= MinimumPhoneDigits && text.All(character => char.IsAsciiDigit(character) || character is '+' or ' ' or '(' or ')' or '-' or '/' or '.'))
            {
                Add(role, "phone", text.Trim(), attached is null ? valueWords : words.Take(label.End).ToList());
            }

            return true;
        }

        if (label?.Label == HeaderLabel.TaxRegistration)
        {
            var text = attached ?? string.Concat(valueWords.Take(3).Select(word => word.Text));
            if (HeaderValueParsers.Identifier(text, MinimumTaxIdDigits) is { } taxId)
            {
                Add(role, "taxRegistrationId", taxId, attached is null ? valueWords.Take(3).ToList() : words.Take(label.End).ToList());
            }

            return true;
        }

        return label is not null && HeaderLabels.IsContactLabel(label.Label);

        void Add(string? party, string property, string value, IReadOnlyList<LayoutWord> evidence)
        {
            if (party == PartyRoles.BuyerContact && property == "taxRegistrationId")
            {
                return; // tax registration belongs to an organisation, not to its contact person
            }

            if (party is not null && evidence.Count > 0)
            {
                var located = new LocatedValue(occurrence, evidence, ValuePosition.Block);
                candidates.Add(Candidate(context, FieldPath.Parse($"{party}.{property}"), FieldValue.FromText(value), located, evidence, value));
            }
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();
}
