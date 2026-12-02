using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>
/// <c>header.documentType</c> from a printed "Purchase Order" title (standalone line segment). Without such a title the
/// type stays Unknown; the endpoint, a PO-number label or the phrase in running text are not evidence. Synthetic content only.
/// </summary>
public sealed class DocumentTypeTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    [Theory]
    [InlineData("PURCHASE ORDER")]
    [InlineData("Purchase Order")]
    [InlineData("purchase order")]
    public async Task TitleAloneOnItsLine_IsAPurchaseOrder(string title)
    {
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 60, title), (60, 100, "PO Number: 4711")));

        Assert.Equal(PurchaseOrderDocumentType.PurchaseOrder, result.PurchaseOrder!.Header.DocumentType);
        var candidate = result.SelectedCandidateFor(PurchaseOrderFields.DocumentType)!;
        Assert.Equal("header.documentType.title", candidate.StrategyId.Value);
        Assert.Equal(title, candidate.RawText);
        var evidence = Assert.Single(candidate.Evidence);
        Assert.Equal(1, evidence.PageNumber);
        Assert.Equal(title.Split(' '), evidence.Words.Select(word => context.GetWord(word).Text));
        Assert.NotNull(evidence.BoundingBox);
    }

    [Fact]
    public async Task TitleBetweenOtherSegments_IsAPurchaseOrder_AndThePoNumberIsUnaffected()
    {
        // The Epicor layout: "PO Number: 200417 ⟶ Purchase Order ⟶ Page: 1 of 1" on one line.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (40, 100, "PO Number: 200417"), (260, 100, "Purchase Order"), (460, 100, "Page: 1 of 1")));

        Assert.Equal(PurchaseOrderDocumentType.PurchaseOrder, result.PurchaseOrder!.Header.DocumentType);
        Assert.Equal("200417", result.PurchaseOrder.Header.PurchaseOrderNumber);
        Assert.Single(result.CandidatesFor(PurchaseOrderFields.PurchaseOrderNumber));
    }

    [Fact]
    public async Task TitleOnEveryPage_ResolvesToOneSelectedOccurrence()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            [(60, 60, "Purchase Order"), (60, 100, "PO Number: 4711")],
            [(60, 60, "Purchase Order")]));

        var resolution = result.ResolutionFor(PurchaseOrderFields.DocumentType)!;
        Assert.Equal(FieldResolutionOutcome.Resolved, resolution.Outcome);
        Assert.Equal(2, resolution.Decisions.Count);
        Assert.Equal(1, result.SelectedCandidateFor(PurchaseOrderFields.DocumentType)!.Evidence[0].PageNumber);
        Assert.Contains("title occurrence", resolution.Explanation, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PO Number: 4711")] // a PO-number label alone: invoices print it too
    [InlineData("Purchase Order No: 4711")] // "Purchase Order" as a label
    [InlineData("Purchase Order: 4711")]
    [InlineData("Purchase Order:")]
    [InlineData("Purchase Order 4711")] // a value in the same segment
    [InlineData("Please quote this purchase order on all invoices")] // running text
    [InlineData("Change Order No: 3")] // a label, not a title
    [InlineData("Cancellation")] // a single keyword (terms-and-conditions heading), not a title
    [InlineData("Cancelled")]
    [InlineData("Order")]
    public async Task WithoutAStandaloneTitle_TheTypeStaysUnknown(string line)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 60, line), (60, 100, "Order Date: 15.03.2026")));

        Assert.Equal(PurchaseOrderDocumentType.Unknown, result.PurchaseOrder!.Header.DocumentType);
        Assert.Empty(result.CandidatesFor(PurchaseOrderFields.DocumentType));
        Assert.Equal(FieldResolutionOutcome.NoCandidate, result.ResolutionFor(PurchaseOrderFields.DocumentType)!.Outcome);
    }

    [Fact]
    public async Task UnknownDocumentType_DoesNotChangeTheStatus()
    {
        var (withTitle, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 60, "Purchase Order"), (60, 100, "PO Number: 4711"), (60, 115, "Order Date: 15.03.2026")));
        var (withoutTitle, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711"), (60, 115, "Order Date: 15.03.2026")));

        Assert.Equal(PurchaseOrderExtractionStatus.Completed, withTitle.Status);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, withoutTitle.Status);
        // No document-type warning; the only warning is the approved Phase 6c one for a document without a line-item table.
        // No document-type warning; the only warning is the approved Phase 6c one for a document without a line-item table.
        Assert.Equal(["LineItems.NoTable"], withoutTitle.Warnings.Select(warning => warning.Code));
    }

    [Theory]
    [InlineData("CHANGE ORDER", PurchaseOrderDocumentType.ChangeOrder)]
    [InlineData("Purchase Order Change", PurchaseOrderDocumentType.ChangeOrder)]
    [InlineData("Revised Purchase Order", PurchaseOrderDocumentType.ChangeOrder)]
    [InlineData("Blanket Purchase Order", PurchaseOrderDocumentType.BlanketOrder)]
    [InlineData("Blanket Order", PurchaseOrderDocumentType.BlanketOrder)]
    [InlineData("Purchase Order Cancellation", PurchaseOrderDocumentType.Cancellation)]
    [InlineData("Cancellation of Purchase Order", PurchaseOrderDocumentType.Cancellation)]
    public async Task SpecificPurchaseOrderTitle_IsRecognised(string title, PurchaseOrderDocumentType expected)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 60, title), (60, 100, "PO Number: 4711"), (60, 115, "Order Date: 15.03.2026")));

        Assert.Equal(expected, result.PurchaseOrder!.Header.DocumentType);
        Assert.Equal(title, result.SelectedCandidateFor(PurchaseOrderFields.DocumentType)!.RawText);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
    }

    [Fact]
    public async Task EpicorChangeOrder_TheChangeOrderHeadingRefinesThePurchaseOrderTitle()
    {
        // Epicor change order: the usual "Purchase Order" title line plus a "Change Order" heading above the lines.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (40, 100, "PO Number: 200417"), (260, 100, "Purchase Order"), (460, 100, "Page: 1 of 1"),
            (60, 130, "Order Date: 15.03.2026"), (260, 200, "Change Order")));

        Assert.Equal(PurchaseOrderDocumentType.ChangeOrder, result.PurchaseOrder!.Header.DocumentType);
        Assert.Equal(FieldResolutionOutcome.Resolved, result.ResolutionFor(PurchaseOrderFields.DocumentType)!.Outcome);
        Assert.Equal("Change Order", Assert.Single(result.CandidatesFor(PurchaseOrderFields.DocumentType)).RawText);
    }

    [Theory]
    [InlineData("INVOICE")]
    [InlineData("Delivery Note")]
    [InlineData("Order Confirmation")]
    [InlineData("Purchase Order Acknowledgement")]
    public async Task NonPurchaseOrderTitle_IsUnsupported_AndRequiresReview(string title)
    {
        // Invoices and delivery notes print the buyer's PO number and dates too.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 60, title), (60, 100, "PO Number: 4711"), (60, 115, "Order Date: 15.03.2026")));

        Assert.Equal(PurchaseOrderDocumentType.Unsupported, result.PurchaseOrder!.Header.DocumentType);
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Contains(result.Warnings, warning => warning.Code == "DocumentType.Unsupported");
        Assert.Equal("4711", result.PurchaseOrder.Header.PurchaseOrderNumber); // extracted values are kept for review
    }

    [Fact]
    public async Task NonPurchaseOrderKeywordAsAColumnHeading_IsNotATitle()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "Purchase Order"), (60, 100, "PO Number: 4711"), (60, 200, "Line"), (200, 200, "Quote"), (340, 200, "Invoice")));

        Assert.Equal(PurchaseOrderDocumentType.PurchaseOrder, result.PurchaseOrder!.Header.DocumentType);
    }

    [Theory]
    [InlineData("Purchase Order", "INVOICE")] // an invoice that also prints a "Purchase Order" heading
    [InlineData("Change Order", "Cancellation Notice")] // two different specific types
    public async Task ConflictingTitles_AreAmbiguous_NotGuessed(string first, string second)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 60, first), (60, 100, second)));

        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.DocumentType)!.Outcome);
        Assert.Equal(PurchaseOrderDocumentType.Unknown, result.PurchaseOrder!.Header.DocumentType);
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
    }

    public void Dispose() => _harness.Dispose();
}
