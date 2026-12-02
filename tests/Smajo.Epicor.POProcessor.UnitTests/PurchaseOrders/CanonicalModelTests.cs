using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>Canonical purchase-order model: header, parties, addresses, money, line items, field paths.</summary>
public sealed class CanonicalModelTests
{
    private static readonly CurrencyCode Eur = CurrencyCode.Create("EUR");

    [Fact]
    public void CompletePurchaseOrder_CanBeRepresented()
    {
        var address = new PostalAddress(lines: ["Example Street 12", "Building B"], city: "Sample City", region: "North", postalCode: "12345", country: "Exampleland", countryCode: "de");
        var purchaseOrder = new PurchaseOrder(
            new PurchaseOrderHeader
            {
                PurchaseOrderNumber = "PO-2026-00417",
                OrderDate = new DateOnly(2026, 3, 15),
                RevisionNumber = "2",
                DocumentType = PurchaseOrderDocumentType.ChangeOrder,
                Currency = Eur,
                Supplier = new Party { Name = "Example Components Ltd", Address = address, TaxRegistrationId = "XX123456789", Email = "sales@example.invalid", Phone = "+00 000 0000", ExternalId = "S-1001" },
                Buyer = new Party { Name = "Sample Trading GmbH" },
                BillToAddress = address,
                ShipToAddress = new PostalAddress(originalText: "Warehouse 7\nSample City"),
                DeliveryAddress = null,
                PaymentTerms = "30 days net",
                DeliveryTerms = "DAP Sample City",
                RequestedDeliveryDate = new DateOnly(2026, 4, 2),
                Subtotal = new Money(1250.00m, Eur),
                TaxAmount = new Money(125.000m, Eur),
                GrandTotal = new Money(1375.00m, Eur),
                Remarks = "Deliver to gate 3",
            },
            [
                new PurchaseOrderLineItem { LineNumber = "10", ItemCode = "1001", Description = "Bracket", Quantity = 100m, UnitOfMeasure = "PCS", UnitPrice = new Money(12.5m, Eur), LineAmount = new Money(1250.00m, Eur), TaxRatePercent = 10m },
                new PurchaseOrderLineItem { LineNumber = "10.1", SupplierItemCode = "SUP-77", Quantity = 2.375m, UnitOfMeasure = "kg", DeliveryDate = new DateOnly(2026, 4, 9), References = [new LineItemReference("Drawing", "D-42")] },
            ]);

        Assert.Equal("PO-2026-00417", purchaseOrder.Header.PurchaseOrderNumber);
        Assert.Equal("DE", purchaseOrder.Header.Supplier!.Address!.CountryCode);
        Assert.Equal(["Example Street 12", "Building B"], purchaseOrder.Header.BillToAddress!.Lines);
        Assert.Equal(2, purchaseOrder.LineItems.Count);
        Assert.Equal(2.375m, purchaseOrder.LineItems[1].Quantity);
        Assert.Equal("D-42", Assert.Single(purchaseOrder.LineItems[1].References).Value);
    }

    [Fact]
    public void EmptyPurchaseOrder_HasNoValues()
    {
        var empty = PurchaseOrder.Empty;

        Assert.Null(empty.Header.PurchaseOrderNumber);
        Assert.Null(empty.Header.Supplier);
        Assert.Null(empty.Header.GrandTotal);
        Assert.Equal(PurchaseOrderDocumentType.Unknown, empty.Header.DocumentType);
        Assert.Empty(empty.LineItems);
        Assert.Empty(new PurchaseOrderLineItem().References);
    }

    [Fact]
    public void BlankText_IsRejected_AndTextIsTrimmed()
    {
        Assert.Throws<DomainException>(() => new PurchaseOrderHeader { PurchaseOrderNumber = "   " });
        Assert.Throws<DomainException>(() => new PurchaseOrderLineItem { Description = "" });
        Assert.Throws<DomainException>(() => new Party { Name = "Valid" } with { Email = " " });
        Assert.Equal("PO-1", new PurchaseOrderHeader { PurchaseOrderNumber = "  PO-1 " }.PurchaseOrderNumber);
    }

    [Fact]
    public void Party_AllowsPartialInformation()
    {
        Assert.True(Party.Empty.IsEmpty);
        var party = new Party { Email = "orders@example.invalid" };

        Assert.False(party.IsEmpty);
        Assert.Null(party.Name);
        Assert.Null(party.Address);
    }

    [Theory]
    [InlineData("EUR", "EUR")]
    [InlineData(" usd ", "USD")]
    [InlineData("chf", "CHF")]
    public void CurrencyCode_AcceptsThreeLetters(string input, string expected)
    {
        Assert.Equal(expected, CurrencyCode.Create(input).Value);
        Assert.Equal(CurrencyCode.Create(expected), CurrencyCode.Create(input));
    }

    [Theory]
    [InlineData("EU")]
    [InlineData("EURO")]
    [InlineData("€")]
    [InlineData("E1R")]
    [InlineData("")]
    public void CurrencyCode_RejectsOtherFormats(string input)
    {
        Assert.False(CurrencyCode.TryCreate(input, out _));
        Assert.Throws<DomainException>(() => CurrencyCode.Create(input));
    }

    [Theory]
    [InlineData("12.5", "12.5")]
    [InlineData("12.50", "12.50")]
    [InlineData("0.125", "0.125")]
    [InlineData("1375", "1375")]
    [InlineData("-40.00", "-40.00")]
    [InlineData("0.00000001", "0.00000001")]
    public void Money_PreservesTheExactDecimalAndScale(string input, string expected)
    {
        Assert.True(Money.TryParseInvariant(input, Eur, out var money));

        Assert.Equal(expected, money.AmountText);
        Assert.Equal(Eur, money.Currency);
    }

    [Theory]
    [InlineData("1,375.00")] // thousands separators are locale-specific: interpreted by later phases, not here
    [InlineData("12,50")]
    [InlineData("€ 12")]
    [InlineData("abc")]
    [InlineData("")]
    public void Money_InvariantParsingRejectsLocaleFormats(string input)
    {
        Assert.False(Money.TryParseInvariant(input, null, out _));
    }

    [Fact]
    public void Money_DoesNotRoundOrConvert()
    {
        var money = new Money(0.1m + 0.2m, CurrencyCode.Create("JPY"));

        Assert.Equal(0.3m, money.Amount);
        Assert.Equal("JPY", money.Currency!.Value);
        Assert.Null(new Money(5m).Currency);
    }

    [Fact]
    public void Address_CanBeStructuredOrUnstructured()
    {
        var unstructured = new PostalAddress(originalText: "Example Street 12\n12345 Sample City\nExampleland");
        var structured = new PostalAddress(lines: ["Example Street 12"], postalCode: "12345", city: "Sample City");

        Assert.Empty(unstructured.Lines);
        Assert.Null(unstructured.City);
        Assert.Null(structured.OriginalText);
        Assert.Equal(new PostalAddress(lines: ["Example Street 12"], postalCode: "12345", city: "Sample City"), structured);
    }

    [Fact]
    public void Address_RequiresContent_AndValidatesTheCountryCodeFormat()
    {
        Assert.Throws<DomainException>(() => new PostalAddress());
        Assert.Throws<DomainException>(() => new PostalAddress(city: "Sample City", countryCode: "DEU"));
        Assert.Throws<DomainException>(() => new PostalAddress(lines: [" "]));
    }

    [Theory]
    [InlineData("header.purchaseOrderNumber", FieldValueKind.Text, null)]
    [InlineData("header.orderDate", FieldValueKind.Date, null)]
    [InlineData("header.grandTotal", FieldValueKind.Money, null)]
    [InlineData("header.currency", FieldValueKind.Currency, null)]
    [InlineData("header.shipToAddress", FieldValueKind.Address, null)]
    [InlineData("header.documentType", FieldValueKind.DocumentType, null)]
    [InlineData("supplier.taxRegistrationId", FieldValueKind.Text, null)]
    [InlineData("buyer.address", FieldValueKind.Address, null)]
    [InlineData("lineItems[0].quantity", FieldValueKind.Decimal, 0)]
    [InlineData("lineItems[12].unitPrice", FieldValueKind.Money, 12)]
    public void FieldPath_KnownPathsHaveAKind(string path, FieldValueKind kind, int? lineIndex)
    {
        var field = FieldPath.Parse(path);

        Assert.Equal(kind, field.Kind);
        Assert.Equal(lineIndex, field.LineIndex);
        Assert.Equal(path, field.ToString());
    }

    [Theory]
    [InlineData("header.unknown")]
    [InlineData("lineItems.quantity")] // index required
    [InlineData("lineItems[-1].quantity")]
    [InlineData("lineItems[01].quantity")]
    [InlineData("header.purchaseOrderNumber[0]")]
    [InlineData("customer.acmeReference")] // no customer-specific fields in the canonical model
    [InlineData("")]
    public void FieldPath_UnknownPathsAreRejected(string path)
    {
        Assert.False(FieldPath.TryParse(path, out _));
    }

    [Fact]
    public void FieldCatalog_ReadsAndWritesHeaderPartyAndLineFields()
    {
        var purchaseOrder = PurchaseOrder.Empty;
        purchaseOrder = PurchaseOrderFieldCatalog.SetValue(purchaseOrder, PurchaseOrderFields.PurchaseOrderNumber, FieldValue.FromText("PO-1"));
        purchaseOrder = PurchaseOrderFieldCatalog.SetValue(purchaseOrder, PurchaseOrderFields.SupplierName, FieldValue.FromText("Example Components Ltd"));
        purchaseOrder = PurchaseOrderFieldCatalog.SetValue(purchaseOrder, FieldPath.Parse("supplier.email"), FieldValue.FromText("sales@example.invalid"));
        purchaseOrder = PurchaseOrderFieldCatalog.SetValue(purchaseOrder, FieldPath.LineItem(2, "quantity"), FieldValue.FromDecimal(3m));

        Assert.Equal("PO-1", purchaseOrder.Header.PurchaseOrderNumber);
        Assert.Equal("Example Components Ltd", purchaseOrder.Header.Supplier!.Name);
        Assert.Equal("sales@example.invalid", purchaseOrder.Header.Supplier.Email);
        Assert.Equal(3, purchaseOrder.LineItems.Count); // intermediate lines are created empty
        Assert.Equal(3m, purchaseOrder.LineItems[2].Quantity);
        Assert.Equal(FieldValue.FromDecimal(3m), PurchaseOrderFieldCatalog.GetValue(purchaseOrder, FieldPath.LineItem(2, "quantity")));
        Assert.Null(PurchaseOrderFieldCatalog.GetValue(purchaseOrder, FieldPath.LineItem(7, "quantity")));
        Assert.Null(PurchaseOrderFieldCatalog.GetValue(purchaseOrder, PurchaseOrderFields.BuyerName));
    }

    [Fact]
    public void FieldCatalog_RejectsValuesOfTheWrongKind()
    {
        Assert.Throws<DomainException>(() => PurchaseOrderFieldCatalog.SetValue(PurchaseOrder.Empty, PurchaseOrderFields.OrderDate, FieldValue.FromText("15.03.2026")));
    }

    [Fact]
    public void FieldCatalog_CoversEveryCanonicalField()
    {
        // 21 header fields (Track F added revisionDate and shippingMethod), 6 fields for each of the three parties
        // (supplier, buyer, buyerContact), 15 line-item fields (Phase 6c added itemRevision and pricingQuantity) and
        // 5 release fields (Track F).
        Assert.Equal(21 + 18 + 15 + 5, PurchaseOrderFieldCatalog.Properties.Count);
        Assert.Contains("lineItems.releases.dueDate", PurchaseOrderFieldCatalog.Properties);
        Assert.Contains("lineItems.itemRevision", PurchaseOrderFieldCatalog.Properties);
        Assert.Contains("lineItems.pricingQuantity", PurchaseOrderFieldCatalog.Properties);
    }

    [Fact]
    public void BuyerContact_IsSeparateFromTheBuyingOrganisation()
    {
        var purchaseOrder = PurchaseOrderFieldCatalog.SetValue(new PurchaseOrder(new PurchaseOrderHeader(), []), PurchaseOrderFields.BuyerContactName, FieldValue.FromText("Jane Doe"));

        Assert.Equal("Jane Doe", purchaseOrder.Header.BuyerContact!.Name);
        Assert.Null(purchaseOrder.Header.Buyer);
        Assert.Equal("Jane Doe", PurchaseOrderFieldCatalog.GetValue(purchaseOrder, PurchaseOrderFields.BuyerContactName)!.Text);
        Assert.Null(PurchaseOrderFieldCatalog.GetValue(purchaseOrder, PurchaseOrderFields.BuyerName));
        Assert.Equal(FieldValueKind.Text, FieldPath.Parse("buyerContact.email").Kind);
    }
}
