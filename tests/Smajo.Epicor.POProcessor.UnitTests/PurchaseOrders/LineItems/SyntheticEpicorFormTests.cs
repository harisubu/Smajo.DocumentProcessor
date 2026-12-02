using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.LineItems;

/// <summary>
/// The synthetic Epicor-style fixtures (Phase 6d/6e): the committed PDFs are exactly the generator output, and the
/// discount/tax/currency form gives its printed optional fields. Invented values only.
/// </summary>
public sealed class SyntheticEpicorFormTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    [Fact]
    public void CommittedFixtures_AreTheGeneratorOutput()
    {
        foreach (var (name, bytes) in new[] { (SyntheticEpicorForms.DiscountTaxFileName, SyntheticEpicorForms.DiscountTax()), (SyntheticEpicorForms.MultiPageFileName, SyntheticEpicorForms.MultiPage()) })
        {
            if (Environment.GetEnvironmentVariable("POPROCESSOR_REGENERATE_FIXTURES") == "1")
            {
                File.WriteAllBytes(Path.Combine(RepositoryFixtures(), name), bytes);
                continue;
            }

            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name)));
        }
    }

    [Fact]
    public async Task DiscountTaxForm_GivesThePrintedOptionalFields_AndTheyAreConsistent()
    {
        var (result, _) = await _harness.RunAsync(SyntheticEpicorForms.DiscountTax());
        var lines = result.PurchaseOrder!.LineItems;
        var eur = CurrencyCode.Create("EUR");

        Assert.Equal(3, lines.Count);
        Assert.Equal(["HX-100", "WS-200", "BR-300"], lines.Select(line => line.ItemCode));
        Assert.Equal("Hex bolt M8 x 40, zinc plated, DIN 933, box of 50", lines[0].Description); // wrapped over two lines

        // Discount: 10 % and 12.50 printed on line 1, only the amount on line 2, nothing on line 3.
        Assert.Equal([10m, null, null], lines.Select(line => line.DiscountPercent));
        Assert.Equal([new Money(12.50m, eur), new Money(5.00m, eur), null], lines.Select(line => line.DiscountAmount));

        // Tax rate and amount, and the line currency from the "Curr" column (the header currency is not inherited).
        Assert.Equal([20m, 20m, 10m], lines.Select(line => line.TaxRatePercent));
        Assert.Equal([new Money(22.50m, eur), new Money(19.00m, eur), new Money(30.00m, eur)], lines.Select(line => line.TaxAmount));
        Assert.All(lines, line => Assert.Equal(eur, line.UnitPrice!.Currency));

        // Delivery dates: one release; two different dates (no date, warning); two identical dates.
        Assert.Equal([new DateOnly(2026, 11, 20), null, new DateOnly(2026, 12, 15)], lines.Select(line => line.DeliveryDate));
        Assert.Equal(FieldPath.LineItem(1, "deliveryDate"), Assert.Single(result.Warnings, warning => warning.Code == "LineItems.MultipleReleaseDates").Field);

        // The synthetic values are consistent: qty × price / pricing qty − discount = net; net × rate = tax; totals.
        foreach (var line in lines)
        {
            var net = (line.Quantity!.Value * line.UnitPrice!.Amount / line.PricingQuantity!.Value) - (line.DiscountAmount?.Amount ?? 0);
            Assert.Equal(line.LineAmount!.Amount, net);
            Assert.Equal(line.TaxAmount!.Amount, line.LineAmount.Amount * line.TaxRatePercent!.Value / 100);
        }

        var header = result.PurchaseOrder.Header;
        Assert.Equal(header.Subtotal!.Amount, lines.Sum(line => line.LineAmount!.Amount));
        Assert.Equal(header.TaxAmount!.Amount, lines.Sum(line => line.TaxAmount!.Amount));
        Assert.Equal(header.GrandTotal!.Amount, header.Subtotal.Amount + header.TaxAmount.Amount);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
    }

    [Fact]
    public async Task DiscountTaxForm_KeepsPrintedTextAndCellEvidence()
    {
        var (result, context) = await _harness.RunAsync(SyntheticEpicorForms.DiscountTax());

        string Raw(string property) => result.SelectedCandidateFor(FieldPath.LineItem(0, property))!.RawText!;
        Assert.Equal(("10%", "12.50", "20%", "22.50"), (Raw("discountPercent"), Raw("discountAmount"), Raw("taxRatePercent"), Raw("taxAmount")));
        var tax = result.SelectedCandidateFor(FieldPath.LineItem(0, "taxAmount"))!;
        Assert.Equal(["22.50"], Assert.Single(tax.Evidence).Words.Select(word => context.GetWord(word).Text));
        Assert.Equal("lineItems.table.cell", tax.StrategyId.Value);
    }

    public void Dispose() => _harness.Dispose();

    private static string RepositoryFixtures()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Smajo.Epicor.POProcessor.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "tests", "Smajo.Epicor.POProcessor.IntegrationTests", "Fixtures");
    }
}
