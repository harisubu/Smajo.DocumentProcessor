using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Classification;

/// <summary>
/// The classification of one page, together with the rule and evidence that produced it.
/// </summary>
public sealed record PageClassification
{
    public PageClassification(int pageNumber, PageContentType contentType, PageClassificationRule rule, PageContentEvidence evidence)
    {
        if (pageNumber < 1)
        {
            throw new DomainException("Page numbers start at 1.");
        }

        if (!Enum.IsDefined(contentType) || !Enum.IsDefined(rule))
        {
            throw new DomainException("Unknown page content type or classification rule.");
        }

        ArgumentNullException.ThrowIfNull(evidence);

        PageNumber = pageNumber;
        ContentType = contentType;
        Rule = rule;
        Evidence = evidence;
    }

    public int PageNumber { get; }

    public PageContentType ContentType { get; }

    public PageClassificationRule Rule { get; }

    public PageContentEvidence Evidence { get; }
}
