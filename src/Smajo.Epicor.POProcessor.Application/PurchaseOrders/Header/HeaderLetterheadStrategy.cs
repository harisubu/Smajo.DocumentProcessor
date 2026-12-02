using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>
/// Track C, <c>header.parties.letterhead</c>: on a layout whose <see cref="LayoutProfile"/> sets
/// <see cref="LayoutProfile.BuyerLetterheadAnchor"/>, the unlabelled letterhead on page 1 is the buyer organisation
/// (the company issuing the purchase order): <c>buyer.name</c>, <c>buyer.address</c> and <c>buyer.phone</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Region: page 1, above the first line carrying the anchor label (for example "PO Number").</item>
/// <item>Lines are grouped by exact <b>baseline</b>, not by vertical overlap: ERP letterheads print wrapped overflow
/// text ("Sp." / "z o.o.") partly over the next line, which overlap grouping would interleave.</item>
/// <item>Name and address come from the left column (<see cref="LayoutProfile.LetterheadMaxX"/>). The first line is the
/// name; the next line continues it only when together they end in a legal form (<see cref="LegalForms"/>, "Sp. z o.o.").
/// The remaining lines are the address, a final country line becomes the country.</item>
/// <item>Phone: the value right of a "Phone"/"Tel" label in the region, continued by digits wrapped onto the next
/// baseline below the value.</item>
/// </list>
/// With a matching profile, nothing is inferred beyond it: without an anchor or a name line, no candidate is proposed.
/// Without a profile the generic rule applies (see ProposeGeneric). Candidates go through the normal resolver, so a
/// conflicting labelled buyer makes the field ambiguous.
/// </remarks>
public sealed class HeaderLetterheadStrategy : IFieldExtractionStrategy
{
    private const int MinimumPhoneDigits = 6;

    /// <summary>Words whose baselines differ by at most this fraction of the smaller height share a baseline.</summary>
    private const double BaselineTolerance = 0.15;

    private static readonly ExtractionStrategyId Rule = new("header.parties.letterhead");

    /// <summary>The rule of letterhead candidates proposed without a layout profile (see <see cref="ProposeGeneric"/>).</summary>
    private static readonly ExtractionStrategyId GenericRule = new("header.parties.letterhead.generic");

    /// <summary>Extraction confidence of a generic letterhead candidate: an inference from the layout, not a label.</summary>
    public const double GenericConfidence = 0.6;

    /// <summary>The generic letterhead is read from the left half of the page.</summary>
    private const double GenericLetterheadMaxX = 0.5;

    private static readonly string[] TitleTokens = [HeaderLayout.Normalize("Purchase"), HeaderLayout.Normalize("Order")];

    private readonly IReadOnlyList<LayoutProfile> _profiles;

    public HeaderLetterheadStrategy(IOptions<PurchaseOrderExtractionOptions> options)
    {
        _profiles = options.Value.LayoutProfiles.Where(profile => !string.IsNullOrWhiteSpace(profile.BuyerLetterheadAnchor)).ToList();
    }

    public ExtractionStrategyId Id { get; } = new("header.parties.letterhead");

    public Task<IReadOnlyList<FieldCandidate>> ProposeCandidatesAsync(PurchaseOrderExtractionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var candidates = new List<FieldCandidate>();
        var profile = _profiles.FirstOrDefault(item => item.Matches(context.Pages.Select(page => page.Text)));
        if (profile is not null && context.Pages.Count > 0)
        {
            Propose(context, context.Pages[0], profile, candidates);
        }
        else if (context.Pages.Count > 0)
        {
            ProposeGeneric(context, context.Pages[0], candidates);
        }

        return Task.FromResult<IReadOnlyList<FieldCandidate>>(candidates);
    }

    /// <summary>
    /// Without a profile: a purchase order is issued by the buyer, so on page 1 of a document titled "Purchase Order"
    /// that has a Supplier/Vendor block and no labelled Buyer/Customer block, the unlabelled letterhead (left half, above
    /// the first party block) is the buyer. Weaker than a label or a profile: the candidates carry the rule
    /// <c>header.parties.letterhead.generic</c> and an extraction confidence of <see cref="GenericConfidence"/>. An
    /// unfilled template ("[Company Name]") proposes nothing; the address ends at the first labelled line ("Phone:",
    /// "Fax:").
    /// </summary>
    private static void ProposeGeneric(PurchaseOrderExtractionContext context, ExtractedPage page, List<FieldCandidate> candidates)
    {
        var lines = HeaderLayout.Build(page);
        if (!lines.Any(line => ContainsTokens(line, TitleTokens)))
        {
            return;
        }

        var blocks = lines
            .SelectMany((line, index) => HeaderLabels.Find(line).Select(match => new LabelOccurrence(lines, index, match)))
            .Where(occurrence => HeaderLabels.IsBlockLabel(occurrence.Match.Label) && (occurrence.Match.HasColon || LabelValueFinder.StartsColumn(occurrence)))
            .ToList();
        if (!blocks.Any(occurrence => occurrence.Match.Label == HeaderLabel.Supplier)
            || blocks.Any(occurrence => occurrence.Match.Label is HeaderLabel.Buyer or HeaderLabel.BuyerOrContact))
        {
            return;
        }

        var firstBlock = blocks.MinBy(occurrence => occurrence.LineIndex)!;
        var baselines = Baselines(page, firstBlock.Line.Top)
            .Select(line => WithoutTitle(line).Where(word => (word.Word.Normalized?.X ?? 0) <= GenericLetterheadMaxX).ToList())
            .Where(line => line.Count > 0)
            .ToList();
        if (baselines.Count == 0)
        {
            return;
        }

        var name = HeaderCandidates.Join(baselines[0]);
        if (!name.Any(char.IsLetter) || HeaderValueParsers.IsPlaceholder(name) || IsLabelled(page.PageNumber, baselines[0]))
        {
            return; // no name line, an unfilled template, or a labelled line: nothing is inferred
        }

        Add("buyer.name", FieldValue.FromText(name), baselines[0], name);
        var addressLines = baselines.Skip(1)
            .TakeWhile(line => !IsLabelled(page.PageNumber, line))
            .Where(line => !HeaderValueParsers.IsPlaceholder(HeaderCandidates.Join(line)))
            .ToList();
        if (addressLines.Count > 0)
        {
            var texts = addressLines.Select(HeaderCandidates.Join).ToList();
            var address = new PostalAddress(originalText: string.Join('\n', texts), lines: texts);
            Add("buyer.address", FieldValue.FromAddress(address), addressLines.SelectMany(line => line).ToList(), address.OriginalText!);
        }

        void Add(string field, FieldValue value, IReadOnlyList<LayoutWord> words, string rawText)
        {
            var evidence = context.CreateEvidence(page.PageNumber, words.Select(word => word.Index).Distinct().ToList(), GenericRule);
            candidates.Add(new FieldCandidate(CandidateId.New(), FieldPath.Parse(field), value, [evidence], GenericRule, new ExtractionConfidence(GenericConfidence), rawText));
        }
    }

    /// <summary>
    /// A line that starts with a header label, or has a label or "Word:" token ending in a colon ("Phone:", "Fax:",
    /// "Website:"), is not a letterhead name/address line. Label words inside a name ("… Customer Services Ltd") are not.
    /// </summary>
    private static bool IsLabelled(int pageNumber, IReadOnlyList<LayoutWord> line) =>
        HeaderLabels.Find(new LayoutLine(pageNumber, line)).Any(match => match.Label != HeaderLabel.Ignored && (match.Start == 0 || match.HasColon))
        || line.Any(word => word.Text.Length > 1 && word.Text.EndsWith(':') && word.Text.Any(char.IsLetter));

    /// <summary>The line without the document title words ("PURCHASE ORDER" may start in the left half).</summary>
    private static List<LayoutWord> WithoutTitle(List<LayoutWord> line)
    {
        for (var start = 0; start + TitleTokens.Length <= line.Count; start++)
        {
            if (TitleTokens.Select((token, offset) => line[start + offset].Token == token).All(match => match))
            {
                return [.. line.Take(start), .. line.Skip(start + TitleTokens.Length)];
            }
        }

        return line;
    }

    private static void Propose(PurchaseOrderExtractionContext context, ExtractedPage page, LayoutProfile profile, List<FieldCandidate> candidates)
    {
        var anchorTokens = profile.BuyerLetterheadAnchor!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(HeaderLayout.Normalize).ToArray();
        var anchor = HeaderLayout.Build(page).FirstOrDefault(line => ContainsTokens(line, anchorTokens));
        if (anchor is null)
        {
            return;
        }

        var baselines = Baselines(page, anchor.Top);
        var lines = baselines
            .Select(line => line.Where(word => (word.Word.Normalized?.X ?? 0) <= profile.LetterheadMaxX).ToList())
            .Where(line => line.Count > 0 && !HeaderLabels.Find(new LayoutLine(page.PageNumber, line)).Any(match => match.Label != HeaderLabel.Ignored))
            .ToList();
        if (lines.Count == 0 || !lines[0].Any(word => word.Text.Any(char.IsLetter)))
        {
            return;
        }

        var nameLines = 1;
        var first = HeaderCandidates.Join(lines[0]);
        if (lines.Count > 1 && !LegalForms.EndsWithLegalForm(first) && LegalForms.EndsWithLegalForm($"{first} {HeaderCandidates.Join(lines[1])}"))
        {
            nameLines = 2;
        }

        var nameWords = lines.Take(nameLines).SelectMany(line => line).ToList();
        var name = HeaderCandidates.Join(nameWords);
        candidates.Add(HeaderCandidates.Create(context, FieldPath.Parse("buyer.name"), FieldValue.FromText(name), page.PageNumber, nameWords, Rule, name));

        var addressLines = lines.Skip(nameLines).ToList();
        if (addressLines.Count > 0)
        {
            var texts = addressLines.Select(HeaderCandidates.Join).ToList();
            string? country = null;
            string? countryCode = null;
            var printed = texts.ToList();
            if (RegionalData.CountryCode(texts[^1]) is { } code)
            {
                (country, countryCode) = (texts[^1], code);
                printed.RemoveAt(printed.Count - 1);
            }

            var address = new PostalAddress(originalText: string.Join('\n', texts), lines: printed, country: country, countryCode: countryCode);
            candidates.Add(HeaderCandidates.Create(
                context, FieldPath.Parse("buyer.address"), FieldValue.FromAddress(address), page.PageNumber, addressLines.SelectMany(line => line).ToList(), Rule, address.OriginalText!));
        }

        if (Phone(baselines, page.PageNumber) is { } phone)
        {
            candidates.Add(HeaderCandidates.Create(context, FieldPath.Parse("buyer.phone"), FieldValue.FromText(phone.Text), page.PageNumber, phone.Words, Rule, phone.Text));
        }
    }

    /// <summary>The words above <paramref name="top"/> grouped by baseline, top to bottom, each left to right.</summary>
    private static List<List<LayoutWord>> Baselines(ExtractedPage page, double top)
    {
        var groups = new List<List<LayoutWord>>();
        var words = page.Words
            .Select((word, index) => new LayoutWord(index, word, HeaderLayout.Normalize(word.Text)))
            .Where(word => word.Bottom > top && word.Text.Trim().Length > 0)
            .OrderByDescending(word => word.Bottom);
        foreach (var word in words)
        {
            var group = groups.LastOrDefault();
            if (group is not null && Math.Abs(group[0].Bottom - word.Bottom) <= BaselineTolerance * Math.Min(group[0].Word.Height, word.Word.Height))
            {
                group.Add(word);
            }
            else
            {
                groups.Add([word]);
            }
        }

        return groups.Select(group => group.OrderBy(word => word.Left).ToList()).ToList();
    }

    private static (string Text, List<LayoutWord> Words)? Phone(List<List<LayoutWord>> baselines, int pageNumber)
    {
        for (var index = 0; index < baselines.Count; index++)
        {
            var line = new LayoutLine(pageNumber, baselines[index]);
            var label = HeaderLabels.Find(line).FirstOrDefault(match => match.Label == HeaderLabel.Phone);
            if (label is null)
            {
                continue;
            }

            var words = baselines[index].Skip(label.End).TakeWhile(IsPhoneToken).ToList();
            if (words.Count == 0)
            {
                return null;
            }

            // Digits wrapped onto the next baseline, below the value ("+48 605 104" / "203").
            if (index + 1 < baselines.Count && words[0].Bottom - baselines[index + 1][0].Bottom <= 2 * words[0].Word.Height)
            {
                words.AddRange(baselines[index + 1].Where(word => word.Left >= words[0].Left - words[0].Word.Height).TakeWhile(IsPhoneToken));
            }

            var text = HeaderCandidates.Join(words);
            return text.Count(char.IsAsciiDigit) >= MinimumPhoneDigits ? (text, words) : null;
        }

        return null;
    }

    private static bool IsPhoneToken(LayoutWord word) =>
        word.Text.Length > 0 && word.Text.Any(char.IsAsciiDigit) && word.Text.All(character => char.IsAsciiDigit(character) || character is '+' or '(' or ')' or '-' or '/' or '.');

    private static bool ContainsTokens(LayoutLine line, string[] tokens)
    {
        for (var start = 0; start + tokens.Length <= line.Words.Count; start++)
        {
            if (tokens.Select((token, offset) => line.Words[start + offset].Token == token).All(match => match))
            {
                return true;
            }
        }

        return false;
    }
}
