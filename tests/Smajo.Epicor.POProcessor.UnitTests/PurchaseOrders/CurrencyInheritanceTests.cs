using System.Text.Json;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>
/// Canonical-model normalisation: header amounts without a currency inherit the resolved <c>header.currency</c>.
/// Candidates and evidence keep what was printed; line items are not changed. Synthetic values only.
/// </summary>
public sealed class CurrencyInheritanceTests : IDisposable
{
    private static readonly CurrencyCode Pln = CurrencyCode.Create("PLN");
    private static readonly CurrencyCode Eur = CurrencyCode.Create("EUR");
    private static readonly CurrencyCode Usd = CurrencyCode.Create("USD");

    private readonly HeaderTestHarness _harness = new();

    public static TheoryData<string> HeaderAmountFields => new()
    {
        "header.subtotal", "header.discountAmount", "header.taxAmount", "header.freightAmount", "header.otherCharges", "header.grandTotal",
    };

    [Fact]
    public void CurrencyInheritingFields_AreExactlyTheSixHeaderAmounts()
    {
        Assert.Equal(
            ["header.subtotal", "header.discountAmount", "header.taxAmount", "header.freightAmount", "header.otherCharges", "header.grandTotal"],
            PurchaseOrderAssembler.CurrencyInheritingFields.Select(field => field.Value));
    }

    [Theory]
    [MemberData(nameof(HeaderAmountFields))]
    public void ResolvedHeaderCurrency_IsInheritedByAnAmountWithoutCurrency(string path)
    {
        var field = FieldPath.Parse(path);
        var result = Finish(Currency(Pln), Amount(field, 512.40m));

        Assert.Equal(new Money(512.40m, Pln), Money(result, field));
        Assert.Null(result.SelectedCandidateFor(field)!.Value.Money!.Currency); // the candidate keeps what was printed
    }

    [Fact]
    public void MissingHeaderCurrency_LeavesAmountsWithoutCurrency()
    {
        var result = Finish(Amount(PurchaseOrderFields.Subtotal, 512.40m), Amount(PurchaseOrderFields.GrandTotal, 512.40m));

        Assert.Null(result.PurchaseOrder!.Header.Currency);
        Assert.Null(result.PurchaseOrder.Header.Subtotal!.Currency);
        Assert.Null(result.PurchaseOrder.Header.GrandTotal!.Currency);
    }

    [Fact]
    public void AmbiguousHeaderCurrency_IsNotInherited_AndPrintedCurrenciesStay()
    {
        var result = Finish(
            Currency(Eur), Currency(Pln),
            Amount(PurchaseOrderFields.Subtotal, 512.40m), Amount(PurchaseOrderFields.GrandTotal, 512.40m, Pln));

        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.Currency)!.Outcome);
        Assert.Null(result.PurchaseOrder!.Header.Currency);
        Assert.Null(result.PurchaseOrder.Header.Subtotal!.Currency);
        Assert.Equal(Pln, result.PurchaseOrder.Header.GrandTotal!.Currency);
    }

    [Fact]
    public void AnAmountsOwnCurrency_IsNeverOverwritten()
    {
        var result = Finish(Currency(Eur), Amount(PurchaseOrderFields.FreightAmount, 15.00m, Usd), Amount(PurchaseOrderFields.Subtotal, 100.00m));

        Assert.Equal(Usd, result.PurchaseOrder!.Header.FreightAmount!.Currency);
        Assert.Equal(Eur, result.PurchaseOrder.Header.Subtotal!.Currency);
    }

    [Fact]
    public void LineItemAmounts_DoNotInherit()
    {
        var unitPrice = FieldPath.LineItem(0, "unitPrice");
        var lineAmount = FieldPath.LineItem(0, "lineAmount");
        var result = Finish(Currency(Pln), Amount(unitPrice, 12.74m), Amount(lineAmount, 12.74m));

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Null(line.UnitPrice!.Currency);
        Assert.Null(line.LineAmount!.Currency);
    }

    [Fact]
    public void InheritHeaderCurrency_KeepsTheAmountAndItsScale()
    {
        var order = new PurchaseOrder(new PurchaseOrderHeader { Currency = Pln, TaxAmount = new Money(0.00m) });

        var normalized = PurchaseOrderAssembler.InheritHeaderCurrency(order);

        Assert.Equal("0.00", normalized.Header.TaxAmount!.AmountText);
        Assert.Equal(Pln, normalized.Header.TaxAmount.Currency);
    }

    [Fact]
    public void InheritHeaderCurrency_WithoutHeaderCurrency_ReturnsTheOrderUnchanged()
    {
        var order = new PurchaseOrder(new PurchaseOrderHeader { TaxAmount = new Money(0.00m) });

        Assert.Same(order, PurchaseOrderAssembler.InheritHeaderCurrency(order));
    }

    [Fact]
    public void Restore_AcceptsInheritedCurrencies()
    {
        var finished = Finish(Currency(Pln), Amount(PurchaseOrderFields.Subtotal, 512.40m));

        var restored = Restore(finished, finished.PurchaseOrder!);

        Assert.Equal(Pln, restored.PurchaseOrder!.Header.Subtotal!.Currency);
    }

    [Fact]
    public void Restore_RejectsAnAmountThatDidNotInheritTheHeaderCurrency()
    {
        var finished = Finish(Currency(Pln), Amount(PurchaseOrderFields.Subtotal, 512.40m));
        var notNormalized = new PurchaseOrder(finished.PurchaseOrder!.Header with { Subtotal = new Money(512.40m) });

        Assert.Throws<DomainException>(() => Restore(finished, notNormalized));
    }

    [Fact]
    public void Restore_RejectsAnInheritedCurrencyOtherThanTheHeaderCurrency()
    {
        var finished = Finish(Currency(Pln), Amount(PurchaseOrderFields.Subtotal, 512.40m));
        var wrong = new PurchaseOrder(finished.PurchaseOrder!.Header with { Subtotal = new Money(512.40m, Eur) });

        Assert.Throws<DomainException>(() => Restore(finished, wrong));
    }

    [Fact]
    public void Restore_RejectsACurrencyOnAnAmountWhenNoHeaderCurrencyIsSet()
    {
        var finished = Finish(Amount(PurchaseOrderFields.Subtotal, 512.40m));
        var invented = new PurchaseOrder(finished.PurchaseOrder!.Header with { Subtotal = new Money(512.40m, Pln) });

        Assert.Throws<DomainException>(() => Restore(finished, invented));
    }

    [Fact]
    public void JsonRoundTrip_KeepsTheInheritedCurrencyInTheModelAndNoneOnTheCandidate()
    {
        var original = Finish(Currency(Pln), Amount(PurchaseOrderFields.Subtotal, 512.40m), Amount(PurchaseOrderFields.GrandTotal, 512.40m, Pln));

        var json = PurchaseOrderExtractionJson.Serialize(original);
        var restored = PurchaseOrderExtractionJson.Deserialize(json);

        Assert.Equal(json, PurchaseOrderExtractionJson.Serialize(restored));
        Assert.Equal(original.PurchaseOrder!.Header, restored.PurchaseOrder!.Header);
        Assert.Equal(Pln, restored.PurchaseOrder.Header.Subtotal!.Currency);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("PLN", root.GetProperty("purchaseOrder").GetProperty("header").GetProperty("subtotal").GetProperty("currency").GetString());
        var candidate = Assert.Single(root.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("field").GetString() == "header.subtotal");
        Assert.Equal(JsonValueKind.Null, candidate.GetProperty("value").GetProperty("money").GetProperty("currency").ValueKind);
    }

    // End to end through the header strategies (synthetic PDFs).

    [Fact]
    public async Task Extraction_BareAmountsInheritTheCurrencyLabel()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "Currency: PLN"), (330, 400, "Subtotal: 512,40"), (330, 413, "Tax: 0,00"), (330, 426, "Total: 512,40")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal(Pln, header.Currency);
        Assert.Equal(new Money(512.40m, Pln), header.Subtotal);
        Assert.Equal(new Money(0.00m, Pln), header.TaxAmount);
        Assert.Equal(new Money(512.40m, Pln), header.GrandTotal);
        Assert.All(result.Candidates.Where(candidate => candidate.Value.Money is not null), candidate => Assert.Null(candidate.Value.Money!.Currency));
    }

    [Fact]
    public async Task Extraction_WithoutCurrencyEvidence_InheritsNothing()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((330, 400, "Subtotal: 512,40"), (330, 426, "Total: 512,40")));

        Assert.Null(result.PurchaseOrder!.Header.Currency);
        Assert.Null(result.PurchaseOrder.Header.Subtotal!.Currency);
        Assert.Null(result.PurchaseOrder.Header.GrandTotal!.Currency);
    }

    [Fact]
    public async Task Extraction_ConflictingCurrencies_InheritNothing_AndKeepPrintedCurrencies()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "Currency: EUR"), (330, 400, "Subtotal: 512.40"), (330, 426, "Total: 512.40 USD")));

        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.Currency)!.Outcome);
        Assert.Null(result.PurchaseOrder!.Header.Currency);
        Assert.Null(result.PurchaseOrder.Header.Subtotal!.Currency);
        Assert.Equal(Usd, result.PurchaseOrder.Header.GrandTotal!.Currency);
    }

    public void Dispose() => _harness.Dispose();

    private static FieldCandidate Currency(CurrencyCode currency) => Candidate(PurchaseOrderFields.Currency, FieldValue.FromCurrency(currency));

    private static FieldCandidate Amount(FieldPath field, decimal amount, CurrencyCode? currency = null) =>
        Candidate(field, FieldValue.FromMoney(new Money(amount, currency)));

    private static FieldCandidate Candidate(FieldPath field, FieldValue value) =>
        new(CandidateId.New(), field, value,
            [new FieldEvidence(1, value.ToString(), [], [ExtractionMethod.PdfText], new NormalizedBoundingBox(0.6, 0.8, 0.1, 0.02, false))],
            SyntheticPurchaseOrders.Strategy);

    private static Money? Money(PurchaseOrderExtractionResult result, FieldPath field) => PurchaseOrderFieldCatalog.GetValue(result.PurchaseOrder!, field)?.Money;

    /// <summary>Finishes an extraction: one value per field resolves, different values are ambiguous.</summary>
    private static PurchaseOrderExtractionResult Finish(params FieldCandidate[] candidates)
    {
        var resolutions = candidates.GroupBy(candidate => candidate.Field).Select(group => group.Select(candidate => candidate.Value).Distinct().Count() == 1
                ? new FieldResolution(group.Key, FieldResolutionOutcome.Resolved,
                    group.Select((candidate, index) => index == 0
                        ? new CandidateDecision(candidate.Id, CandidateDecisionStatus.Selected)
                        : new CandidateDecision(candidate.Id, CandidateDecisionStatus.Rejected, "Duplicate.")).ToList(),
                    "Single value.", SyntheticPurchaseOrders.Resolver)
                : new FieldResolution(group.Key, FieldResolutionOutcome.Ambiguous,
                    group.Select(candidate => new CandidateDecision(candidate.Id, CandidateDecisionStatus.Undecided)).ToList(),
                    "Different values.", SyntheticPurchaseOrders.Resolver))
            .ToList();

        return PurchaseOrderExtractionResult.NotStarted(PurchaseOrderExtractionId.New(), SyntheticPurchaseOrders.DocumentId)
            .Start(SyntheticPurchaseOrders.Started)
            .Finish(PurchaseOrderExtractionStatus.Completed, candidates, resolutions, [], null, SyntheticPurchaseOrders.Finished);
    }

    private static PurchaseOrderExtractionResult Restore(PurchaseOrderExtractionResult result, PurchaseOrder purchaseOrder) =>
        PurchaseOrderExtractionResult.Restore(
            result.Id, result.DocumentId, result.Status, purchaseOrder, result.Candidates, result.Resolutions, result.Warnings,
            result.Validation, result.Failure, result.StartedAt, result.FinishedAt);
}
