using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>
/// Track C: the document's own date order, the Epicor-style letterhead layout profile and wrapped descriptions.
/// Synthetic content only.
/// </summary>
public sealed class LayoutProfileTests : IDisposable
{
    private static readonly LayoutProfile EpicorProfile = new()
    {
        Name = "Epicor POForm 001",
        Markers = ["POForm:001:00", "Vendor:"],
        BuyerLetterheadAnchor = "PO Number",
    };

    private readonly HeaderTestHarness _harness = new(new HeaderLetterheadStrategy(Options.Create(new PurchaseOrderExtractionOptions { LayoutProfiles = [EpicorProfile] })));

    [Fact]
    public async Task AmbiguousDate_IsReadInTheOrderProvenByAnotherDateOfTheDocument()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "PO Number: 4711"), (60, 115, "Order Date: 5/23/2026"), (60, 130, "Delivery Date: 4/6/2026")));

        Assert.Equal(new DateOnly(2026, 4, 6), result.PurchaseOrder!.Header.RequestedDeliveryDate);
        var resolution = result.ResolutionFor(PurchaseOrderFields.RequestedDeliveryDate)!;
        Assert.Equal(FieldResolutionOutcome.Resolved, resolution.Outcome);
        Assert.Contains("'5/23/2026'", resolution.Explanation, StringComparison.Ordinal);
        var rejected = Assert.Single(resolution.Decisions, decision => decision.Status == CandidateDecisionStatus.Rejected);
        Assert.Contains("month first", rejected.Reason, StringComparison.Ordinal);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
    }

    [Fact]
    public async Task ContradictingDateOrders_LeaveTheDateAmbiguous()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "PO Number: 4711"), (60, 115, "Order Date: 5/23/2026"), (60, 130, "Delivery Date: 4/6/2026"),
            (60, 145, "Expected Delivery Date: 23/10/2026")));

        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.RequestedDeliveryDate)!.Outcome);
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
    }

    [Fact]
    public async Task EpicorLetterhead_IsTheBuyer_WithWrappedLegalFormAndPhone()
    {
        var (result, _) = await _harness.RunAsync(EpicorLikePdf(withMarker: true));

        var buyer = result.PurchaseOrder!.Header.Buyer!;
        Assert.Equal("Example Works Sp. z o.o.", buyer.Name);
        Assert.Equal(["Sample Street 1", "00-001 Sample Town"], buyer.Address!.Lines);
        Assert.Equal("PL", buyer.Address.CountryCode);
        Assert.Equal("+48 600 100 200", buyer.Phone);
        Assert.Equal("header.parties.letterhead", result.SelectedCandidateFor(FieldPath.Parse("buyer.name"))!.StrategyId.Value);
    }

    [Fact]
    public async Task WithoutTheLayoutMarker_TheLetterheadIsNotRead()
    {
        var (result, _) = await _harness.RunAsync(EpicorLikePdf(withMarker: false));

        Assert.Null(result.PurchaseOrder!.Header.Buyer);
        Assert.Equal(FieldResolutionOutcome.NoCandidate, result.ResolutionFor(FieldPath.Parse("buyer.name"))!.Outcome);
    }

    [Theory]
    [InlineData(new[] { "Glue FLEX-", "GRIP 200ml" }, "Glue FLEX-GRIP 200ml")] // word broken at a hyphen
    [InlineData(new[] { "Cable -", "black" }, "Cable - black")] // a standalone dash keeps its spaces
    [InlineData(new[] { "Steel plate", "10 mm" }, "Steel plate 10 mm")]
    public void WrappedDescriptionLines_AreJoinedAsPrinted(string[] lines, string expected) =>
        Assert.Equal(expected, LineItemTableExtractor.JoinDescription(lines));

    private static byte[] EpicorLikePdf(bool withMarker)
    {
        var lines = new List<(double X, double Top, string Text)>
        {
            (40, 40, "Example Works Sp."), (420, 40, "Phone: +48 600 100"),
            (40, 50, "z o.o."), (500, 50, "200"),
            (40, 62, "Sample Street 1"), (40, 74, "00-001 Sample Town"), (40, 86, "Poland"),
            (40, 120, "PO Number: 4711"), (40, 135, "Order Date: 15.03.2026"),
            (40, 160, "Vendor:"), (300, 160, "Ship To:"),
        };
        if (withMarker)
        {
            lines.Add((40, 700, "POForm:001:00"));
        }

        return HeaderTestHarness.Pdf([.. lines]);
    }

    public void Dispose() => _harness.Dispose();
}
