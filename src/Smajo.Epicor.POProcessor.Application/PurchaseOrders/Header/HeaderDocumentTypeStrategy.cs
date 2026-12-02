using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

/// <summary>
/// <c>header.documentType</c>: the document type from a printed document <b>title</b>.
/// </summary>
/// <remarks>
/// <para>
/// A title is a standalone segment of a line: exactly the title words, without label punctuation (':' or '#'),
/// separated from any other words on the line by a wide gap (more than <see cref="SegmentGapLineHeights"/> line
/// heights), or alone on its line. For example "PO Number: 200417 ⟶ Purchase Order ⟶ Page: 1 of 1" or a
/// "CHANGE ORDER" heading. Titles of non-purchase-order documents (<see cref="PurchaseOrderDocumentType.Unsupported"/>)
/// must additionally be the <b>only</b> segment on their line, so a column heading such as "Quote" in a table header
/// row is never read as a document title.
/// </para>
/// <para>
/// Purchase-order family: "Purchase Order" → <see cref="PurchaseOrderDocumentType.PurchaseOrder"/>; change, blanket
/// and cancellation titles → the specific type. A specific title <b>refines</b> a generic "Purchase Order" title on
/// the same document (an Epicor change order prints both "Purchase Order" and "Change Order"), so only the specific
/// candidates are proposed. Two different specific or unsupported types are all proposed and the resolver reports
/// the field as ambiguous: the type is never guessed.
/// </para>
/// <para>
/// Deliberately <b>not</b> evidence: the endpoint or extractor that was called; a "PO Number" label on its own (invoices
/// and delivery notes print the buyer's PO number too); "Purchase Order" used as a label ("Purchase Order No: 4711",
/// "Purchase Order: 4711") or followed by a value; any title phrase inside running text; single keywords such as
/// "Cancelled", "Revised" or "Cancellation" (terms-and-conditions headings, line statuses). Without a title no
/// candidate is proposed and the type stays <see cref="PurchaseOrderDocumentType.Unknown"/>.
/// </para>
/// </remarks>
public sealed class HeaderDocumentTypeStrategy : IFieldExtractionStrategy
{
    /// <summary>Words further apart than this many line heights belong to different segments of a line.</summary>
    public const double SegmentGapLineHeights = 2.0;

    /// <summary>The title vocabulary (normalised tokens, see <see cref="HeaderLayout.Normalize"/>) and the type it states.</summary>
    private static readonly (string[] Tokens, PurchaseOrderDocumentType Type)[] Titles = new (string Phrase, PurchaseOrderDocumentType Type)[]
    {
        ("purchase order", PurchaseOrderDocumentType.PurchaseOrder),

        ("change order", PurchaseOrderDocumentType.ChangeOrder), ("purchase order change", PurchaseOrderDocumentType.ChangeOrder),
        ("purchase order amendment", PurchaseOrderDocumentType.ChangeOrder), ("purchase order revision", PurchaseOrderDocumentType.ChangeOrder),
        ("amended purchase order", PurchaseOrderDocumentType.ChangeOrder), ("revised purchase order", PurchaseOrderDocumentType.ChangeOrder),
        ("change purchase order", PurchaseOrderDocumentType.ChangeOrder), ("order change", PurchaseOrderDocumentType.ChangeOrder),
        ("po change", PurchaseOrderDocumentType.ChangeOrder), ("po amendment", PurchaseOrderDocumentType.ChangeOrder),

        ("blanket order", PurchaseOrderDocumentType.BlanketOrder), ("blanket purchase order", PurchaseOrderDocumentType.BlanketOrder),
        ("blanket po", PurchaseOrderDocumentType.BlanketOrder), ("framework order", PurchaseOrderDocumentType.BlanketOrder),

        ("purchase order cancellation", PurchaseOrderDocumentType.Cancellation), ("order cancellation", PurchaseOrderDocumentType.Cancellation),
        ("po cancellation", PurchaseOrderDocumentType.Cancellation), ("cancellation of purchase order", PurchaseOrderDocumentType.Cancellation),
        ("cancellation of order", PurchaseOrderDocumentType.Cancellation), ("cancelled purchase order", PurchaseOrderDocumentType.Cancellation),
        ("canceled purchase order", PurchaseOrderDocumentType.Cancellation), ("cancellation notice", PurchaseOrderDocumentType.Cancellation),

        // Other business documents. They often print the buyer's PO number, so they must not pass as purchase orders.
        ("invoice", PurchaseOrderDocumentType.Unsupported), ("tax invoice", PurchaseOrderDocumentType.Unsupported),
        ("commercial invoice", PurchaseOrderDocumentType.Unsupported), ("proforma invoice", PurchaseOrderDocumentType.Unsupported),
        ("pro forma invoice", PurchaseOrderDocumentType.Unsupported), ("pro-forma invoice", PurchaseOrderDocumentType.Unsupported),
        ("credit note", PurchaseOrderDocumentType.Unsupported), ("credit memo", PurchaseOrderDocumentType.Unsupported),
        ("debit note", PurchaseOrderDocumentType.Unsupported), ("delivery note", PurchaseOrderDocumentType.Unsupported),
        ("dispatch note", PurchaseOrderDocumentType.Unsupported), ("despatch note", PurchaseOrderDocumentType.Unsupported),
        ("packing slip", PurchaseOrderDocumentType.Unsupported), ("packing list", PurchaseOrderDocumentType.Unsupported),
        ("goods received note", PurchaseOrderDocumentType.Unsupported), ("bill of lading", PurchaseOrderDocumentType.Unsupported),
        ("quotation", PurchaseOrderDocumentType.Unsupported), ("quote", PurchaseOrderDocumentType.Unsupported),
        ("sales quotation", PurchaseOrderDocumentType.Unsupported), ("request for quotation", PurchaseOrderDocumentType.Unsupported),
        ("request for quote", PurchaseOrderDocumentType.Unsupported), ("order confirmation", PurchaseOrderDocumentType.Unsupported),
        ("sales order confirmation", PurchaseOrderDocumentType.Unsupported), ("order acknowledgement", PurchaseOrderDocumentType.Unsupported),
        ("order acknowledgment", PurchaseOrderDocumentType.Unsupported), ("purchase order acknowledgement", PurchaseOrderDocumentType.Unsupported),
        ("purchase order acknowledgment", PurchaseOrderDocumentType.Unsupported), ("remittance advice", PurchaseOrderDocumentType.Unsupported),
        ("statement of account", PurchaseOrderDocumentType.Unsupported),
    }
    .Select(entry => (entry.Phrase.Split(' ').Select(HeaderLayout.Normalize).ToArray(), entry.Type))
    .ToArray();

    private static readonly ExtractionStrategyId TitleRule = new("header.documentType.title");

    public ExtractionStrategyId Id { get; } = new("header.documentType");

    public Task<IReadOnlyList<FieldCandidate>> ProposeCandidatesAsync(PurchaseOrderExtractionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        var candidates = new List<(FieldCandidate Candidate, PurchaseOrderDocumentType Type)>();
        foreach (var page in context.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var line in HeaderLayout.Build(page))
            {
                var segments = Segments(line).ToList();
                foreach (var segment in segments)
                {
                    if (TitleType(segment, aloneOnLine: segments.Count == 1) is { } type)
                    {
                        candidates.Add((HeaderCandidates.Create(
                            context, PurchaseOrderFields.DocumentType, FieldValue.FromDocumentType(type), line.PageNumber, segment, TitleRule, HeaderCandidates.Join(segment)), type));
                    }
                }
            }
        }

        // A specific purchase-order title (change, blanket, cancellation) refines the generic "Purchase Order" title.
        if (candidates.Any(entry => entry.Type is PurchaseOrderDocumentType.ChangeOrder or PurchaseOrderDocumentType.BlanketOrder or PurchaseOrderDocumentType.Cancellation))
        {
            candidates.RemoveAll(entry => entry.Type == PurchaseOrderDocumentType.PurchaseOrder);
        }

        return Task.FromResult<IReadOnlyList<FieldCandidate>>(candidates.Select(entry => entry.Candidate).ToList());
    }

    /// <summary>The line's words split at wide horizontal gaps.</summary>
    private static IEnumerable<IReadOnlyList<LayoutWord>> Segments(LayoutLine line)
    {
        var segment = new List<LayoutWord>();
        foreach (var word in line.Words)
        {
            if (segment.Count > 0 && word.Left - segment[^1].Right > SegmentGapLineHeights * line.Height)
            {
                yield return segment;
                segment = [];
            }

            segment.Add(word);
        }

        if (segment.Count > 0)
        {
            yield return segment;
        }
    }

    /// <summary>The type stated by a segment that consists of exactly a title, without label punctuation (':' or '#').</summary>
    private static PurchaseOrderDocumentType? TitleType(IReadOnlyList<LayoutWord> segment, bool aloneOnLine)
    {
        if (segment.Any(word => word.Text.Contains(':', StringComparison.Ordinal) || word.Text.Contains('#', StringComparison.Ordinal)))
        {
            return null;
        }

        foreach (var (tokens, type) in Titles)
        {
            if (segment.Select(word => word.Token).SequenceEqual(tokens, StringComparer.Ordinal))
            {
                return type == PurchaseOrderDocumentType.Unsupported && !aloneOnLine ? null : type;
            }
        }

        return null;
    }
}
