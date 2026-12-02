using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>
/// Track D: number conventions proven by the document, glued currency codes and symbols, and configured layout-profile
/// conventions. Synthetic content only.
/// </summary>
public sealed class ConventionTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    [Theory]
    [InlineData("Tax Amount: 12.50", "1375")] // '.' is the decimal separator → "1,375" groups thousands
    [InlineData("Tax Amount: 12,50", "1.375")] // ',' is the decimal separator → "1,375" is a decimal
    public async Task AmbiguousAmount_IsReadWithTheDecimalSeparatorProvenByTheDocument(string proof, string expected)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711"), (60, 115, proof), (60, 130, "Total: 1,375")));

        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result.PurchaseOrder!.Header.GrandTotal!.Amount);
        var resolution = result.ResolutionFor(PurchaseOrderFields.GrandTotal)!;
        Assert.Equal(FieldResolutionOutcome.Resolved, resolution.Outcome);
        var rejected = Assert.Single(resolution.Decisions, decision => decision.Status == CandidateDecisionStatus.Rejected);
        Assert.Contains("decimal separator", rejected.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Freight: 4,50")] // contradicts "12.50"
    [InlineData(null)] // nothing proves a separator
    public async Task WithoutAConsistentProof_TheAmountStaysAmbiguous(string? second)
    {
        var lines = new List<(double, double, string)> { (60, 100, "PO Number: 4711"), (60, 115, "Tax Amount: 12.50"), (60, 130, "Total: 1,375") };
        if (second is null)
        {
            lines.RemoveAt(1);
        }
        else
        {
            lines.Add((60, 145, second));
        }

        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf([.. lines]));

        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.GrandTotal)!.Outcome);
        Assert.Null(result.PurchaseOrder!.Header.GrandTotal);
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
    }

    [Theory]
    [InlineData("Total: 1.234,56EUR", "1234.56", "EUR")] // ISO code glued to the number
    [InlineData("Total: USD1,234.56", "1234.56", "USD")]
    [InlineData("Total: C$99.00", "99.00", "CAD")]
    [InlineData("Total: 250,00Kč", "250.00", "CZK")]
    [InlineData("Total: $99.00", "99.00", null)] // "$" names several currencies: none is guessed
    public void CurrencyCodesAndSymbols_AreRecognised(string line, string amount, string? currency)
    {
        var token = line["Total: ".Length..];
        var amounts = HeaderValueParsers.Amounts(token, out var symbol);

        Assert.Equal(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), Assert.Single(amounts));
        Assert.Equal(currency, RegionalData.CurrencyForSymbol(symbol)?.Value);
    }

    [Fact]
    public void LettersThatAreNotACurrencyCode_AreNotStripped() =>
        Assert.Empty(HeaderValueParsers.Amounts("100PCS", out _));

    [Fact]
    public async Task ConfiguredProfileConventions_ApplyWhenTheDocumentProvesNothing()
    {
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "PO Number: 4711"), (60, 115, "Delivery Date: 4/6/2026"), (60, 130, "Total: 1,375"), (60, 700, "FORM-X1")));
        var resolver = Resolver(new LayoutProfile { Name = "Form X", Markers = ["FORM-X1"], DateOrder = "DayFirst", DecimalSeparator = "," });

        var resolutions = resolver.Resolve(result.Candidates, context);

        var date = resolutions.Single(item => item.Field == PurchaseOrderFields.RequestedDeliveryDate);
        Assert.Equal(FieldResolutionOutcome.Resolved, date.Outcome);
        Assert.Equal(new DateOnly(2026, 6, 4), result.Candidates.Single(candidate => candidate.Id == date.SelectedCandidateId).Value.Date);
        Assert.Contains("layout profile 'Form X'", date.Explanation, StringComparison.Ordinal);

        var total = resolutions.Single(item => item.Field == PurchaseOrderFields.GrandTotal);
        Assert.Equal(1.375m, result.Candidates.Single(candidate => candidate.Id == total.SelectedCandidateId).Value.Money!.Amount);
    }

    [Fact]
    public async Task DocumentProofContradictingTheProfile_LeavesTheValueAmbiguous()
    {
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "PO Number: 4711"), (60, 115, "Order Date: 23/5/2026"), (60, 130, "Delivery Date: 4/6/2026"), (60, 700, "FORM-X1")));
        var resolver = Resolver(new LayoutProfile { Name = "Form X", Markers = ["FORM-X1"], DateOrder = "MonthFirst" });

        var date = resolver.Resolve(result.Candidates, context).Single(item => item.Field == PurchaseOrderFields.RequestedDeliveryDate);

        Assert.Equal(FieldResolutionOutcome.Ambiguous, date.Outcome);
    }

    [Fact]
    public async Task ProfileForAnotherLayout_IsNotApplied()
    {
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711"), (60, 115, "Delivery Date: 4/6/2026")));
        var resolver = Resolver(new LayoutProfile { Name = "Form X", Markers = ["FORM-X1"], DateOrder = "DayFirst" });

        Assert.Equal(FieldResolutionOutcome.Ambiguous, resolver.Resolve(result.Candidates, context).Single(item => item.Field == PurchaseOrderFields.RequestedDeliveryDate).Outcome);
    }

    private static HeaderFieldResolver Resolver(LayoutProfile profile) =>
        new(Options.Create(new PurchaseOrderExtractionOptions { LayoutProfiles = [profile] }));

    public void Dispose() => _harness.Dispose();
}
