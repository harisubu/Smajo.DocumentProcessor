using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>
/// Phase 5b header accuracy rules: boxed party blocks (label gap and indentation), specific "… Subtotal" labels,
/// PLN / zł currency, and the buyer organisation versus the purchasing agent. Synthetic content only.
/// </summary>
public sealed class HeaderAccuracyTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    // ---------------------------------------------------------------------------------------------------------------
    // 1. Party blocks
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A boxed ERP layout: "Vendor:" and "Ship To:" box titles with the block content well below the title (about 2.7
    /// line heights) and indented to the right of it (about 3 and 1.5 line heights).
    /// </summary>
    private static (double, double, string)[] BoxedPartyBlocks =>
    [
        (60, 60, "PO Number: 7001"), (60, 73, "Order Date: 2026-03-15"),
        (40, 100, "Vendor:"), (300, 100, "Ship To:"),
        (62, 126, "PHU Example Sp. z o.o."), (311, 126, "Example Works Sp. z o.o."),
        (62, 139, "ul. Sample 29,"), (311, 139, "Sample Street 1c,"),
        (62, 152, "40-000 Sample City"), (311, 152, "Sample Town 43-440"),
        (62, 165, "Poland"), (311, 165, "Poland"),
        (20, 210, "Phone:"), (180, 210, "Fax:"),
    ];

    [Fact]
    public async Task VendorBlock_BelowALargerGapAndIndented_IsExtracted()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(BoxedPartyBlocks));
        var supplier = result.PurchaseOrder!.Header.Supplier!;

        Assert.Equal("PHU Example Sp. z o.o.", supplier.Name);
        Assert.Equal(["ul. Sample 29,", "40-000 Sample City"], supplier.Address!.Lines);
        Assert.Equal("Poland", supplier.Address.Country);
        Assert.Equal("PL", supplier.Address.CountryCode);
        Assert.Null(supplier.Phone); // the empty "Phone:" label further down is not part of the block
    }

    [Fact]
    public async Task ShipToBlock_BelowALargerGapAndIndented_IsExtracted_AndKeptSeparateFromTheVendor()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(BoxedPartyBlocks));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal(["Example Works Sp. z o.o.", "Sample Street 1c,", "Sample Town 43-440"], header.ShipToAddress!.Lines);
        Assert.Equal("PL", header.ShipToAddress.CountryCode);
        Assert.Null(header.Buyer); // the ship-to organisation is never taken as the buyer
        Assert.Null(header.BuyerContact);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
    }

    [Fact]
    public async Task BoxedBlocks_KeepWordLevelEvidence()
    {
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(BoxedPartyBlocks));

        var name = result.SelectedCandidateFor(PurchaseOrderFields.SupplierName)!;
        Assert.Equal("header.parties.block", name.StrategyId.Value);
        Assert.Equal("PHU Example Sp. z o.o.", name.Evidence[0].SourceText);
        Assert.Equal(["PHU", "Example", "Sp.", "z", "o.o."], name.Evidence[0].Words.Select(reference => context.GetWord(reference).Text));
        Assert.NotNull(name.Evidence[0].BoundingBox);

        var shipTo = result.SelectedCandidateFor(PurchaseOrderFields.ShipToAddress)!;
        Assert.DoesNotContain(shipTo.Evidence[0].Words, reference => context.GetWord(reference).Text == "PHU");
    }

    [Fact]
    public async Task BoxedBlocks_FromOcrWords_AreExtractedWithOcrEvidence()
    {
        var page = OcrWords.Page(1, ExtractionMethod.Ocr,
            (40, 100, "Vendor:", 0.9), (300, 100, "Ship To:", 0.9),
            (65, 132, "PHU Example Sp. z o.o.", 0.8), (311, 132, "Example Works Sp. z o.o.", 0.8),
            (65, 145, "ul. Sample 29,", 0.8), (311, 145, "Sample Street 1c,", 0.8),
            (65, 158, "Poland", 0.8), (311, 158, "Poland", 0.8));
        var (result, _) = await _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.Ocr));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("PHU Example Sp. z o.o.", header.Supplier!.Name);
        Assert.Equal(["Example Works Sp. z o.o.", "Sample Street 1c,"], header.ShipToAddress!.Lines);
        Assert.Equal([ExtractionMethod.Ocr], result.SelectedCandidateFor(PurchaseOrderFields.SupplierName)!.Evidence[0].ExtractionMethods);
    }

    [Fact]
    public async Task SideBySideSupplierAndBuyerBlocks_BelowTheirLabels_StaySeparate()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (40, 100, "Supplier:"), (300, 100, "Buyer:"),
            (50, 124, "Example Components"), (305, 124, "Sample Trading"),
            (50, 137, "Example Street 12"), (305, 137, "Main Road 1"),
            (50, 150, "Germany"), (305, 150, "United Kingdom")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Example Components", header.Supplier!.Name);
        Assert.Equal(["Example Street 12"], header.Supplier.Address!.Lines);
        Assert.Equal("DE", header.Supplier.Address.CountryCode);
        Assert.Equal("Sample Trading", header.Buyer!.Name); // name plus address lines: the organisation
        Assert.Equal(["Main Road 1"], header.Buyer.Address!.Lines);
        Assert.Equal("GB", header.Buyer.Address.CountryCode);
        Assert.Null(header.BuyerContact);
    }

    [Fact]
    public async Task SeveralPartyBlocksInOneColumn_EndAtTheNextBlockLabel()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "Supplier:"),
            (60, 113, "Example Components Ltd"),
            (60, 126, "Example Street 12"),
            (60, 139, "Germany"),
            (60, 152, "Bill To:"),
            (60, 165, "Accounts Payable"),
            (60, 178, "Sample Town"),
            (60, 191, "Ship To:"),
            (60, 204, "Warehouse 7")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal(["Example Street 12"], header.Supplier!.Address!.Lines);
        Assert.Equal(["Accounts Payable", "Sample Town"], header.BillToAddress!.Lines);
        Assert.Equal(["Warehouse 7"], header.ShipToAddress!.Lines);
    }

    [Fact]
    public async Task UnrelatedTextInAnotherColumnBetweenLabelAndBlock_IsIgnored()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (40, 100, "Vendor:"),
            (420, 112, "Page 1 of 1"),
            (62, 126, "Example Components Ltd"),
            (62, 139, "Example Street 12")));
        var supplier = result.PurchaseOrder!.Header.Supplier!;

        Assert.Equal("Example Components Ltd", supplier.Name);
        Assert.Equal(["Example Street 12"], supplier.Address!.Lines);
    }

    [Fact]
    public async Task TextFarBelowTheLabel_IsNotTakenAsTheBlock()
    {
        // About six line heights below the label: a different section, not the block's first line.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (40, 100, "Vendor:"),
            (62, 150, "Line Part Number Order Qty"),
            (62, 163, "1 Bracket 100")));

        Assert.Null(result.PurchaseOrder!.Header.Supplier);
        Assert.Empty(result.CandidatesFor(PurchaseOrderFields.SupplierName));
    }

    [Fact]
    public async Task TextIndentedFarToTheRightOfTheLabel_IsNotTakenAsTheBlock()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (40, 100, "Vendor:"),
            (140, 113, "Example Components Ltd")));

        Assert.Null(result.PurchaseOrder!.Header.Supplier);
    }

    [Fact]
    public async Task LaterBlockLines_StillNeedTheTightLineSpacing()
    {
        // The relaxed gap applies to the first line only: a table below the block is not appended to the address.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (40, 100, "Vendor:"),
            (62, 126, "Example Components Ltd"),
            (62, 139, "Example Street 12"),
            (62, 170, "Line Part Number Order Qty")));
        var supplier = result.PurchaseOrder!.Header.Supplier!;

        Assert.Equal("Example Components Ltd", supplier.Name);
        Assert.Equal(["Example Street 12"], supplier.Address!.Lines);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 2. Subtotal, tax subtotal and misc. charge subtotal
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SpecificSubtotalLabels_MapToTheirOwnFields()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (300, 400, "Line(s) Subtotal: 512,40"),
            (300, 413, "Misc. Charge Subtotal: 0,00"),
            (300, 426, "Tax Subtotal: 0,00"),
            (300, 445, "Total: 512,40")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("512.40", header.Subtotal!.AmountText);
        Assert.Equal("0.00", header.OtherCharges!.AmountText);
        Assert.Equal("0.00", header.TaxAmount!.AmountText);
        Assert.Equal("512.40", header.GrandTotal!.AmountText);
        Assert.Single(result.CandidatesFor(PurchaseOrderFields.Subtotal));
        Assert.Equal(FieldResolutionOutcome.Resolved, result.ResolutionFor(PurchaseOrderFields.Subtotal)!.Outcome);
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == "Header.FieldAmbiguous");
    }

    [Fact]
    public async Task SpecificSubtotalLabels_InADifferentOrder_MapToTheSameFields()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (300, 400, "Tax Subtotal: 19,00"),
            (300, 413, "Line(s) Subtotal: 100,00"),
            (300, 426, "Misc. Charge Subtotal: 5,00")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("100.00", header.Subtotal!.AmountText);
        Assert.Equal("19.00", header.TaxAmount!.AmountText);
        Assert.Equal("5.00", header.OtherCharges!.AmountText);
    }

    [Theory]
    [InlineData("Tax Subtotal: 12.00", "header.taxAmount")]
    [InlineData("Tax Sub Total: 12.00", "header.taxAmount")]
    [InlineData("VAT Subtotal: 12.00", "header.taxAmount")]
    [InlineData("Misc. Charge Subtotal: 12.00", "header.otherCharges")]
    [InlineData("Misc Charges Subtotal: 12.00", "header.otherCharges")]
    [InlineData("Miscellaneous Charges: 12.00", "header.otherCharges")]
    [InlineData("Line(s) Subtotal: 12.00", "header.subtotal")]
    [InlineData("Lines Subtotal: 12.00", "header.subtotal")]
    [InlineData("Subtotal: 12.00", "header.subtotal")]
    public async Task EachSubtotalLabel_ProducesExactlyOneCandidateForItsField(string line, string field)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((300, 400, line)));

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(field, candidate.Field.Value);
        Assert.Equal(12.00m, candidate.Value.Money!.Amount);
    }

    [Fact]
    public async Task TwoGenuineGeneralSubtotals_RemainAmbiguous()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "PO Number: 4711"), (60, 113, "Order Date: 2026-03-15"),
            (300, 400, "Line(s) Subtotal: 120.00"),
            (300, 413, "Tax Subtotal: 22.80"),
            (300, 500, "Subtotal: 100.00")));

        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.Subtotal)!.Outcome);
        Assert.Equal(2, result.CandidatesFor(PurchaseOrderFields.Subtotal).Count);
        Assert.Equal("22.80", result.PurchaseOrder!.Header.TaxAmount!.AmountText); // the specific label is unaffected
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 3. PLN / zł currency
    // ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Total: 512,40 zł", "512.40", "PLN")]
    [InlineData("Total: 512,40 ZŁ", "512.40", "PLN")]
    [InlineData("Total: 512,40 Zł", "512.40", "PLN")]
    [InlineData("Total: 512,40zł", "512.40", "PLN")]
    [InlineData("Total: 512,40 zł.", "512.40", "PLN")]
    [InlineData("Total: 512.40 PLN", "512.40", "PLN")]
    [InlineData("Total: PLN 512,40", "512.40", "PLN")]
    [InlineData("Total: 512,40 (PLN)", "512.40", "PLN")]
    [InlineData("Total: 1.234,56 zł", "1234.56", "PLN")]
    [InlineData("Total: 1,234.56 zł", "1234.56", "PLN")]
    [InlineData("Total: 512,40", "512.40", null)]
    [InlineData("Total: $512.40", "512.40", null)] // "$" is used by several currencies: still not mapped
    [InlineData("Total: 512.40 €", "512.40", "EUR")]
    [InlineData("Total: £512.40", "512.40", "GBP")]
    [InlineData("Total: 512.40 CHF", "512.40", "CHF")]
    public async Task CurrencyEvidence_SetsTheAmountAndDocumentCurrency(string line, string amount, string? currency)
    {
        // PDF-text words built directly: the synthetic PDF writer uses Latin-1 and cannot encode 'ł' or '€'.
        var page = OcrWords.Page(1, ExtractionMethod.PdfText, (330, 400, line, null));
        var (result, _) = await _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.PdfText));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal(amount, header.GrandTotal!.AmountText);
        Assert.Equal(currency, header.GrandTotal.Currency?.Value);
        Assert.Equal(currency, header.Currency?.Value);
    }

    [Fact]
    public async Task DocumentCurrencyFromAnAmount_ReferencesTheCurrencyWord()
    {
        var page = OcrWords.Page(1, ExtractionMethod.PdfText, (330, 400, "Total: 512,40 zł", null));
        var (result, context) = await _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.PdfText));

        var currency = result.SelectedCandidateFor(PurchaseOrderFields.Currency)!;
        Assert.Equal("header.amounts.right", currency.StrategyId.Value);
        Assert.Equal("zł", currency.RawText);
        Assert.Equal("zł", context.GetWord(Assert.Single(currency.Evidence[0].Words)).Text);
    }

    [Fact]
    public async Task PolishAddressWithoutCurrencyEvidence_DoesNotProducePln()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "Supplier:"), (60, 113, "Example Sp. z o.o."), (60, 126, "Warszawa"), (60, 139, "Poland"),
            (300, 400, "Total: 512,40")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("PL", header.Supplier!.Address!.CountryCode);
        Assert.Null(header.Currency);
        Assert.Null(header.GrandTotal!.Currency);
        Assert.Empty(result.CandidatesFor(PurchaseOrderFields.Currency));
    }

    [Fact]
    public async Task ConflictingCurrencyEvidence_RequiresReview()
    {
        var page = OcrWords.Page(1, ExtractionMethod.PdfText,
            (60, 100, "Currency: EUR", null), (330, 400, "Total: 512,40 zł", null));
        var (result, _) = await _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.PdfText));

        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.Currency)!.Outcome);
        Assert.Null(result.PurchaseOrder!.Header.Currency);
        Assert.Equal("PLN", result.PurchaseOrder.Header.GrandTotal!.Currency!.Value); // the amount keeps its printed currency
    }

    [Fact]
    public async Task CurrencyLabelAndMatchingAmountCurrency_Resolve()
    {
        var page = OcrWords.Page(1, ExtractionMethod.PdfText,
            (60, 100, "Currency: PLN", null), (330, 400, "Total: 512,40 zł", null));
        var (result, _) = await _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.PdfText));

        Assert.Equal(FieldResolutionOutcome.Resolved, result.ResolutionFor(PurchaseOrderFields.Currency)!.Outcome);
        Assert.Equal("PLN", result.PurchaseOrder!.Header.Currency!.Value);
        Assert.Equal("header.currency.right", result.SelectedCandidateFor(PurchaseOrderFields.Currency)!.StrategyId.Value);
    }

    [Theory]
    [InlineData("zł", "PLN")]
    [InlineData("ZŁ", "PLN")]
    [InlineData(" zł ", "PLN")]
    [InlineData("€", "EUR")]
    [InlineData("US$", "USD")]
    [InlineData("$", null)]
    [InlineData("¥", null)]
    [InlineData("zl", null)] // without the Polish 'ł' it is not the symbol
    public void CurrencySymbols_MapOnlyWhenUnambiguous(string symbol, string? expected)
    {
        Assert.Equal(expected, RegionalData.CurrencyForSymbol(symbol)?.Value);
    }

    [Theory]
    [InlineData("512,40zł", "512.40", "zł")]
    [InlineData("512,40ZŁ", "512.40", "ZŁ")]
    [InlineData("zł512,40", "512.40", "zł")]
    [InlineData("1.375,00€", "1375.00", "€")]
    public void Amounts_StripAttachedSymbolsInAnyCase(string token, string expected, string symbol)
    {
        var amount = Assert.Single(HeaderValueParsers.Amounts(token, out var found));

        Assert.Equal(expected, amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(symbol, found);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 4. Buyer organisation versus purchasing agent
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task BuyerWithAPersonNameOnOneLine_IsTheBuyerContact()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 60, "Example Works Sp. z o.o."), (60, 73, "Sample Street 1c"), // unlabelled letterhead
            (80, 400, "Buyer: Jane Doe"), (360, 400, "Line(s) Subtotal: 512,40")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Jane Doe", header.BuyerContact!.Name);
        Assert.Null(header.Buyer); // not inferred from the letterhead
        Assert.Equal(FieldResolutionOutcome.NoCandidate, result.ResolutionFor(PurchaseOrderFields.BuyerName)!.Outcome);
        Assert.Equal("512.40", header.Subtotal!.AmountText);
    }

    [Theory]
    [InlineData("Buyer: Sample Trading GmbH")]
    [InlineData("Buyer: Sample Trading Ltd.")]
    [InlineData("Buyer: Example Works Sp. z o.o.")]
    [InlineData("Buyer: Example Holding S.A.")]
    [InlineData("Buyer: Example Inc")]
    public async Task BuyerWithALegalFormOnOneLine_IsTheBuyingOrganisation(string line)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, line)));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal(line["Buyer: ".Length..], header.Buyer!.Name);
        Assert.Null(header.BuyerContact);
    }

    [Fact]
    public async Task BuyerBlockWithAddressLines_IsTheBuyingOrganisation_EvenWithoutALegalForm()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "Buyer:"), (60, 113, "Sample Trading"), (60, 126, "Main Road 1"), (60, 139, "United Kingdom")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Sample Trading", header.Buyer!.Name);
        Assert.Equal("GB", header.Buyer.Address!.CountryCode);
        Assert.Null(header.BuyerContact);
    }

    [Theory]
    [InlineData("Purchasing Agent: Jane Doe")]
    [InlineData("Buyer Contact: Jane Doe")]
    [InlineData("Contact Person: Jane Doe")]
    public async Task ExplicitContactLabels_AreAlwaysTheBuyerContact(string line)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, line)));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Jane Doe", header.BuyerContact!.Name);
        Assert.Null(header.Buyer);
    }

    [Fact]
    public async Task ExplicitContactLabel_WithALegalFormName_IsStillTheContact()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "Purchasing Agent: Sample Trading GmbH")));

        Assert.Equal("Sample Trading GmbH", result.PurchaseOrder!.Header.BuyerContact!.Name);
        Assert.Null(result.PurchaseOrder.Header.Buyer);
    }

    [Fact]
    public async Task BuyerContact_TakesNameEmailAndPhone_ButNeverAnAddressOrTaxId()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "Buyer: Jane Doe"),
            (60, 113, "Tel: +48 32 123 45 67"),
            (60, 126, "jane.doe@example.invalid"),
            (60, 139, "VAT No: PL1234567890")));
        var contact = result.PurchaseOrder!.Header.BuyerContact!;

        Assert.Equal("Jane Doe", contact.Name);
        Assert.Equal("+48 32 123 45 67", contact.Phone);
        Assert.Equal("jane.doe@example.invalid", contact.Email);
        Assert.Null(contact.Address);
        Assert.Null(contact.TaxRegistrationId);
        Assert.Null(result.PurchaseOrder.Header.Buyer);
    }

    [Fact]
    public async Task CustomerLabel_KeepsItsOrganisationMeaning()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "Customer: Jane Doe")));

        Assert.Equal("Jane Doe", result.PurchaseOrder!.Header.Buyer!.Name); // only "Buyer" is subject to the agent rule
        Assert.Null(result.PurchaseOrder.Header.BuyerContact);
    }

    [Theory]
    [InlineData("Sample Trading GmbH", true)]
    [InlineData("Sample GmbH & Co. KG", true)]
    [InlineData("Sample Trading Ltd.", true)]
    [InlineData("Sample Trading Limited", true)]
    [InlineData("Sample Corp.", true)]
    [InlineData("Sample LLC", true)]
    [InlineData("Smith & Co.", true)]
    [InlineData("PHU Example Sp. z o.o.", true)]
    [InlineData("PHU Example Sp.z o.o.", true)]
    [InlineData("PHU EXAMPLE SP. Z O.O.", true)]
    [InlineData("Example Holding S.A.", true)]
    [InlineData("Example S.p.A.", true)]
    [InlineData("Example B.V.", true)]
    [InlineData("Example A/S", true)]
    [InlineData("Example s.r.o.", true)]
    [InlineData("Example Kft", true)]
    [InlineData("Jane Doe", false)]
    [InlineData("Sample Trading", false)]
    [InlineData("Example Co", false)] // "Co" alone is not a recognised form
    [InlineData("Saltd", false)] // forms match whole words only
    [InlineData("GmbH Sample", false)] // the form must end the name
    public void LegalForms_RecogniseOrganisationNames(string name, bool expected)
    {
        Assert.Equal(expected, LegalForms.EndsWithLegalForm(name));
    }

    [Fact]
    public void LegalForms_EveryListedFormIsRecognisedOnItsOwn()
    {
        Assert.All(LegalForms.All, form => Assert.True(LegalForms.EndsWithLegalForm($"Example {form}"), form));
    }

    public void Dispose() => _harness.Dispose();
}
