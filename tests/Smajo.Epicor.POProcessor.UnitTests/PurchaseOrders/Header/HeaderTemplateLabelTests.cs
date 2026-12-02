using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>
/// Generic template rules (synthetic layouts only). Step 1: "POR"/"PO Ref" PO-number labels, "Requested By" as the buyer
/// contact, form-template placeholders ("[Company Name]") that are never values. Step 2: block labels that start a
/// column ("VENDOR … SHIP TO" without colons) and value blocks to the right of their label.
/// </summary>
public sealed class HeaderTemplateLabelTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    [Theory]
    [InlineData("POR 70412")]
    [InlineData("POR: 70412")]
    [InlineData("PO Ref: 70412")]
    [InlineData("PO Reference 70412")]
    [InlineData("Purchase Order Ref: 70412")]
    public async Task PurchaseOrderReferenceLabels_YieldThePoNumber(string line)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 60, "PURCHASE ORDER"), (330, 100, line), (330, 115, "Date: 2026-03-15")));

        Assert.Equal("70412", result.PurchaseOrder!.Header.PurchaseOrderNumber);
    }

    [Theory]
    [InlineData("REQUESTED BY")]
    [InlineData("Requested By:")]
    [InlineData("Requester:")]
    public async Task RequestedBy_IsTheBuyerContact(string label)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "PURCHASE ORDER"),
            (330, 100, "PO Number: 70412"),
            (60, 160, label),
            (60, 173, "Alex Example"),
            (60, 240, "Subtotal: 10.00")));

        var contact = result.PurchaseOrder!.Header.BuyerContact;
        Assert.Equal("Alex Example", contact?.Name);
        Assert.Null(contact?.Address); // a contact person never gets an address
    }

    [Fact]
    public async Task TemplatePlaceholders_AreNoValues()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "PURCHASE ORDER"),
            (330, 100, "PO Number: 70412"),
            (60, 160, "Supplier:"), (330, 160, "Ship To:"),
            (60, 173, "Example Supplies Ltd"), (330, 173, "[Name]"),
            (60, 186, "[Street Address]"), (330, 186, "[Company Name]"),
            (60, 199, "12 Sample Road"), (330, 199, "[City, ST ZIP]"),
            (60, 212, "Sample Town"), (330, 212, "[Phone]"),
            (60, 300, "Subtotal: 10.00")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Example Supplies Ltd", header.Supplier?.Name);
        Assert.Equal(["12 Sample Road", "Sample Town"], header.Supplier?.Address?.Lines);
        Assert.Null(header.ShipToAddress);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.RawText?.Contains('[', StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task SideBySideBlockLabelsWithoutColon_StartColumns()
    {
        // "VENDOR … SHIP TO" on one line, no colons, both blocks below their labels.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "PURCHASE ORDER"),
            (330, 100, "PO Number: 70412"),
            (60, 160, "VENDOR"), (330, 160, "SHIP TO"),
            (60, 173, "Example Supplies Ltd"), (330, 173, "Sample Warehouse"),
            (60, 186, "12 Sample Road"), (330, 186, "4 Depot Lane"),
            (60, 199, "Sample Town"), (330, 199, "Example City"),
            (60, 300, "Subtotal: 10.00")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Example Supplies Ltd", header.Supplier?.Name);
        Assert.Equal(["Sample Warehouse", "4 Depot Lane", "Example City"], header.ShipToAddress?.Lines);
    }

    [Fact]
    public async Task ColumnLabel_WithValueBlockFarToTheRight()
    {
        // "Supplier      SHIP TO            4 Depot Lane," — the ship-to block starts on the label line, far right.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "PURCHASE ORDER"),
            (330, 100, "PO Number: 70412"),
            (60, 160, "Supplier"), (250, 160, "SHIP TO"), (420, 160, "4 Depot Lane,"),
            (60, 173, "Example Supplies Ltd"), (420, 173, "Example City,"),
            (60, 186, "12 Sample Road"), (420, 186, "EX1 2AB"),
            (60, 199, "Sample Town"),
            (60, 300, "Subtotal: 10.00")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Example Supplies Ltd", header.Supplier?.Name);
        Assert.Equal(["12 Sample Road", "Sample Town"], header.Supplier?.Address?.Lines);
        Assert.Equal(["4 Depot Lane,", "Example City,", "EX1 2AB"], header.ShipToAddress?.Lines);
    }

    [Fact]
    public async Task BlockLabelInRunningText_IsNotABlock()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "PURCHASE ORDER"),
            (330, 100, "PO Number: 70412"),
            (60, 160, "Please ship to the address agreed"),
            (60, 173, "Example City Depot"),
            (60, 300, "Subtotal: 10.00")));

        Assert.Null(result.PurchaseOrder!.Header.ShipToAddress);
    }

    [Fact]
    public async Task Letterhead_IsTheBuyer_WhenASupplierBlockExists()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(Letterhead("Example Buyer Holdings Ltd", "VENDOR")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Example Buyer Holdings Ltd", header.Buyer?.Name);
        Assert.Equal(["7 Example Park,", "Sample City EX1 2AB"], header.Buyer?.Address?.Lines); // stops before "Phone:"
        Assert.Equal("Example Supplies Ltd", header.Supplier?.Name);
        var name = Assert.Single(result.Candidates, candidate => candidate.Field.Value == "buyer.name");
        Assert.Equal("header.parties.letterhead.generic", name.StrategyId.Value);
        Assert.Equal(HeaderLetterheadStrategy.GenericConfidence, name.Confidence!.Value);
    }

    [Fact]
    public async Task Letterhead_UnfilledTemplate_ProposesNothing()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(Letterhead("[Company Name]", "VENDOR")));

        Assert.Null(result.PurchaseOrder!.Header.Buyer);
        Assert.DoesNotContain(result.Candidates, candidate => candidate.Field.Value.StartsWith("buyer.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Letterhead_IsNotUsed_WithoutSupplierBlockOrWithALabelledCustomer()
    {
        var withoutSupplier = await _harness.RunAsync(HeaderTestHarness.Pdf(Letterhead("Example Buyer Holdings Ltd", "SHIP TO")));
        Assert.Null(withoutSupplier.Result.PurchaseOrder!.Header.Buyer);

        var withCustomer = await _harness.RunAsync(HeaderTestHarness.Pdf([
            .. Letterhead("Example Buyer Holdings Ltd", "VENDOR"),
            (60, 250, "Customer:"), (60, 263, "Labelled Customer GmbH"), (60, 276, "Sample Street 3"),
        ]));
        Assert.Equal("Labelled Customer GmbH", withCustomer.Result.PurchaseOrder!.Header.Buyer?.Name);
        Assert.DoesNotContain(withCustomer.Result.Candidates, candidate => candidate.StrategyId.Value == "header.parties.letterhead.generic");
    }

    /// <summary>A letterhead (name, two address lines, phone) left of a right-aligned title, then a party block.</summary>
    private static (double, double, string)[] Letterhead(string name, string blockLabel) =>
    [
        (60, 60, name), (380, 60, "PURCHASE ORDER"),
        (60, 75, "7 Example Park,"), (380, 75, "PO Number: 70412"),
        (60, 90, "Sample City EX1 2AB"), (380, 90, "Date: 2026-03-15"),
        (60, 105, "Phone: 0100 200300"),
        (60, 140, blockLabel),
        (60, 153, "Example Supplies Ltd"),
        (60, 166, "12 Sample Road"),
        (60, 320, "Subtotal: 10.00"),
    ];

    [Theory]
    [InlineData("[Company Name]", true)]
    [InlineData("[City, ST ZIP]", true)]
    [InlineData("[Name, Phone #, E-mail]", true)]
    [InlineData(" [Phone], ", true)]
    [InlineData("[12345]", false)]
    [InlineData("[]", false)]
    [InlineData("Example [Branch] Ltd", false)]
    [InlineData("[A] and [B]", false)]
    [InlineData(null, false)]
    public void IsPlaceholder_OnlyWholeBracketedTextWithLetters(string? text, bool expected) =>
        Assert.Equal(expected, HeaderValueParsers.IsPlaceholder(text));

    public void Dispose() => _harness.Dispose();
}
