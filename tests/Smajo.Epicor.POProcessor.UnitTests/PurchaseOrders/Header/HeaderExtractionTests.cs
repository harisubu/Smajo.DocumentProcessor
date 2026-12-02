using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Header;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Common;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

/// <summary>
/// Phase 5 header extraction, end to end on synthetic PDFs (real PdfPig extraction) and synthetic OCR words.
/// </summary>
public sealed class HeaderExtractionTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    private static (double, double, string)[] StandardHeader =>
    [
        (60, 60, "PURCHASE ORDER"),
        (60, 100, "PO Number: PO-2026-00417"), (330, 100, "Revision: 2"),
        (60, 115, "Order Date: 15.03.2026"), (330, 115, "Currency: EUR"),
        (60, 130, "Payment Terms: 30 days net"), (330, 130, "Incoterms: DAP Sample City"),
        (60, 145, "Delivery Date: 2026-04-02"),
        (60, 190, "Supplier:"), (330, 190, "Ship To:"),
        (60, 203, "Example Components Ltd"), (330, 203, "Sample Trading GmbH"),
        (60, 216, "Example Street 12"), (330, 216, "Warehouse 7"),
        (60, 229, "12345 Sample City"), (330, 229, "Sample City"),
        (60, 242, "Germany"),
        (60, 255, "Tel: +49 30 1234567"),
        (60, 268, "sales@example.invalid"),
        (60, 281, "VAT No: DE123456789"),
        (60, 330, "Pos Item Qty Price Total"),
        (60, 345, "1 Bracket 100 12.50 1,250.00"),
        (330, 400, "Subtotal: 1,250.00 EUR"),
        (330, 413, "VAT (10%) 125.00 EUR"),
        (330, 426, "Freight: 15.00"),
        (330, 439, "Grand Total: 1,390.00 EUR"),
    ];

    [Fact]
    public async Task StandardHeader_IsExtractedAndCompleted()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(StandardHeader));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
        Assert.Equal("PO-2026-00417", header.PurchaseOrderNumber);
        Assert.Equal("2", header.RevisionNumber);
        Assert.Equal(new DateOnly(2026, 3, 15), header.OrderDate);
        Assert.Equal(new DateOnly(2026, 4, 2), header.RequestedDeliveryDate);
        Assert.Equal("EUR", header.Currency!.Value);
        Assert.Equal("30 days net", header.PaymentTerms);
        Assert.Equal("DAP Sample City", header.DeliveryTerms);

        Assert.Equal("1250.00", header.Subtotal!.AmountText);
        Assert.Equal("EUR", header.Subtotal.Currency!.Value);
        Assert.Equal("125.00", header.TaxAmount!.AmountText);
        Assert.Equal("15.00", header.FreightAmount!.AmountText);
        Assert.Equal("EUR", header.FreightAmount.Currency!.Value); // none printed next to it: inherits the resolved header currency
        Assert.Null(result.SelectedCandidateFor(PurchaseOrderFields.FreightAmount)!.Value.Money!.Currency); // the candidate keeps what was printed
        Assert.Equal(PurchaseOrderDocumentType.PurchaseOrder, header.DocumentType); // "PURCHASE ORDER" title
        Assert.Equal("1390.00", header.GrandTotal!.AmountText);
        Assert.Null(header.DiscountAmount);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task StandardHeader_ExtractsSupplierAndShipTo()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(StandardHeader));
        var header = result.PurchaseOrder!.Header;
        var supplier = header.Supplier!;

        Assert.Equal("Example Components Ltd", supplier.Name);
        Assert.Equal(["Example Street 12", "12345 Sample City"], supplier.Address!.Lines);
        Assert.Equal("Germany", supplier.Address.Country);
        Assert.Equal("DE", supplier.Address.CountryCode);
        Assert.Equal("Example Street 12\n12345 Sample City\nGermany", supplier.Address.OriginalText);
        Assert.Equal("+49 30 1234567", supplier.Phone);
        Assert.Equal("sales@example.invalid", supplier.Email);
        Assert.Equal("DE123456789", supplier.TaxRegistrationId);

        Assert.Equal(["Sample Trading GmbH", "Warehouse 7", "Sample City"], header.ShipToAddress!.Lines);
        Assert.Null(header.ShipToAddress.CountryCode);
        Assert.Null(header.Buyer); // no buyer label: not inferred from other text
    }

    [Fact]
    public async Task Evidence_ReferencesTheActualWords()
    {
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(StandardHeader));

        Assert.NotEmpty(result.Candidates);
        foreach (var candidate in result.Candidates)
        {
            Assert.Null(candidate.Confidence); // no extraction confidence is invented
            foreach (var evidence in candidate.Evidence)
            {
                var words = evidence.ResolveWords(context.Document);
                Assert.Equal(evidence.SourceText, string.Join(' ', words.Select(word => word.Text)));
                Assert.Equal(candidate.StrategyId, evidence.StrategyId);
                Assert.Equal(HeaderTestHarness.DocumentId, evidence.DocumentId);
                Assert.Equal(HeaderTestHarness.Now, evidence.CreatedAt);
                Assert.Equal([ExtractionMethod.PdfText], evidence.ExtractionMethods);
                Assert.Null(evidence.OcrConfidence);
                Assert.NotNull(evidence.BoundingBox);
                Assert.All(evidence.Words, reference => Assert.Equal(evidence.PageNumber, reference.PageNumber));
            }
        }

        var number = result.SelectedCandidateFor(PurchaseOrderFields.PurchaseOrderNumber)!;
        Assert.Equal("header.identification.right", number.StrategyId.Value);
        Assert.Equal("PO-2026-00417", number.Evidence[0].SourceText);
        Assert.Equal("PO-2026-00417", context.GetWord(number.Evidence[0].Words[0]).Text);

        var total = result.SelectedCandidateFor(PurchaseOrderFields.GrandTotal)!;
        Assert.Equal("1,390.00 EUR", total.RawText);
        Assert.Equal(2, total.Evidence[0].Words.Count);
    }

    [Theory]
    [InlineData("Purchase Order No: 4500012345", "4500012345")]
    [InlineData("Order Reference: OR-7781", "OR-7781")]
    [InlineData("Order No. 2026/118", "2026/118")]
    [InlineData("PO# 77-1200", "77-1200")]
    [InlineData("P.O. Number: A1B2C3", "A1B2C3")]
    [InlineData("PO#4711", "4711")]
    [InlineData("Purchase Order:PO-9", "PO-9")]
    public async Task LabelVariations_AreRecognised(string line, string expected)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, line), (60, 115, "Date: 2026-03-15")));

        Assert.Equal(expected, result.PurchaseOrder!.Header.PurchaseOrderNumber);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
    }

    [Fact]
    public async Task BoxedLayout_ValueBelowTheLabel()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "PO Number"), (220, 100, "Order Date"), (380, 100, "Currency"),
            (60, 113, "PO-55-A"), (220, 113, "March 15, 2026"), (380, 113, "USD")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("PO-55-A", header.PurchaseOrderNumber);
        Assert.Equal(new DateOnly(2026, 3, 15), header.OrderDate);
        Assert.Equal("USD", header.Currency!.Value);
        Assert.Equal("header.identification.below", result.SelectedCandidateFor(PurchaseOrderFields.PurchaseOrderNumber)!.StrategyId.Value);
    }

    [Fact]
    public async Task BuyerBlock_AndBillToAddress()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "PO Number: 881"), (60, 113, "Date: 2026-01-05"),
            (60, 160, "Buyer: Sample Trading GmbH"), (330, 160, "Bill To:"),
            (60, 173, "Main Road 1"), (330, 173, "Accounts Payable"),
            (60, 186, "Sample Town, United Kingdom"), (330, 186, "PO Box 77"),
            (60, 199, "Customer No: C-1001"), (330, 199, "Sample Town"),
            (330, 212, "UK")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal("Sample Trading GmbH", header.Buyer!.Name);
        Assert.Equal(["Main Road 1", "Sample Town, United Kingdom"], header.Buyer.Address!.Lines);
        Assert.Equal("United Kingdom", header.Buyer.Address.Country);
        Assert.Equal("GB", header.Buyer.Address.CountryCode);
        Assert.Equal("C-1001", header.Buyer.ExternalId);
        Assert.Equal(["Accounts Payable", "PO Box 77", "Sample Town"], header.BillToAddress!.Lines);
        Assert.Equal("GB", header.BillToAddress.CountryCode);
        Assert.Equal("881", header.PurchaseOrderNumber); // "PO Box 77" in the address is not a PO number
    }

    [Fact]
    public async Task HeaderOnSeveralPages_DuplicatesAreResolvedAndTotalsComeFromTheLastPage()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            [(60, 100, "PO Number: PO-2026-00417"), (60, 115, "Order Date: 2026-03-15")],
            [(60, 60, "PO Number: PO-2026-00417"), (330, 400, "Total: 9,876.54 GBP")]));

        var resolution = result.ResolutionFor(PurchaseOrderFields.PurchaseOrderNumber)!;
        Assert.Equal(FieldResolutionOutcome.Resolved, resolution.Outcome);
        Assert.Equal(2, result.CandidatesFor(PurchaseOrderFields.PurchaseOrderNumber).Count);
        Assert.Equal(1, result.SelectedCandidateFor(PurchaseOrderFields.PurchaseOrderNumber)!.Evidence[0].PageNumber);
        var rejected = Assert.Single(resolution.Decisions, decision => decision.Status == CandidateDecisionStatus.Rejected);
        Assert.Contains("Duplicate occurrence", rejected.Reason);
        Assert.Contains("page 2", rejected.Reason);

        var total = result.SelectedCandidateFor(PurchaseOrderFields.GrandTotal)!;
        Assert.Equal(2, total.Evidence[0].PageNumber);
        Assert.Equal("9876.54", result.PurchaseOrder!.Header.GrandTotal!.AmountText);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
    }

    [Fact]
    public async Task ConflictingCandidates_AreNotSilentlyAccepted()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 100, "PO Number: PO-1001"), (60, 115, "Order Date: 2026-03-15"), (60, 700, "Order Reference: PO-1002")));

        var resolution = result.ResolutionFor(PurchaseOrderFields.PurchaseOrderNumber)!;
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Equal(FieldResolutionOutcome.Ambiguous, resolution.Outcome);
        Assert.All(resolution.Decisions, decision => Assert.Equal(CandidateDecisionStatus.Undecided, decision.Status));
        Assert.Equal(2, result.CandidatesFor(PurchaseOrderFields.PurchaseOrderNumber).Count); // both kept with evidence
        Assert.Null(result.PurchaseOrder!.Header.PurchaseOrderNumber);
        Assert.Contains(result.Warnings, warning => warning.Code == "Header.FieldAmbiguous" && warning.Field == PurchaseOrderFields.PurchaseOrderNumber);
    }

    [Fact]
    public async Task AmbiguousNumericDate_RequiresReview()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711"), (60, 115, "Order Date: 03/04/2026")));

        var candidates = result.CandidatesFor(PurchaseOrderFields.OrderDate);
        Assert.Equal([new DateOnly(2026, 4, 3), new DateOnly(2026, 3, 4)], candidates.Select(candidate => candidate.Value.Date!.Value));
        Assert.All(candidates, candidate => Assert.Equal("03/04/2026", candidate.RawText));
        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.OrderDate)!.Outcome);
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Null(result.PurchaseOrder!.Header.OrderDate);
    }

    [Theory]
    [InlineData("Order Date: 31.02.2026")]
    [InlineData("Order Date: 2026-13-01")]
    [InlineData("Order Date: 15/15/2026")]
    [InlineData("Order Date: TBC")]
    public async Task MalformedDates_ProduceNoCandidate(string line)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711"), (60, 115, line)));

        Assert.Empty(result.CandidatesFor(PurchaseOrderFields.OrderDate));
        Assert.Equal(FieldResolutionOutcome.NoCandidate, result.ResolutionFor(PurchaseOrderFields.OrderDate)!.Outcome);
        Assert.Equal(PurchaseOrderExtractionStatus.PartiallyCompleted, result.Status);
        Assert.Contains(result.Warnings, warning => warning.Code == "Header.KeyFieldMissing" && warning.Field == PurchaseOrderFields.OrderDate);
    }

    [Fact]
    public async Task MissingFields_StayAbsent()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711")));
        var header = result.PurchaseOrder!.Header;

        Assert.Equal(PurchaseOrderExtractionStatus.PartiallyCompleted, result.Status);
        Assert.Equal("4711", header.PurchaseOrderNumber);
        Assert.Null(header.OrderDate);
        Assert.Null(header.Supplier);
        Assert.Null(header.GrandTotal);
        Assert.Null(header.Currency);
        Assert.Equal(HeaderFields.All.Count, result.Resolutions.Count);
        Assert.Equal(HeaderFields.All.Count - 1, result.Resolutions.Count(resolution => resolution.Outcome == FieldResolutionOutcome.NoCandidate));
    }

    [Theory]
    [InlineData("Total: 1.375,00 €", "1375.00", "EUR")]
    [InlineData("Total: €1,375.00", "1375.00", "EUR")]
    [InlineData("Total: USD 1,375.00", "1375.00", "USD")]
    [InlineData("Total: 1'375.50 CHF", "1375.50", "CHF")]
    [InlineData("Total: £12.5", "12.5", "GBP")]
    [InlineData("Total: 1,375.5000 JPY", "1375.5000", "JPY")]
    [InlineData("Total: 0.125", "0.125", null)]
    [InlineData("Total: $1,375.00", "1375.00", null)] // "$" is used by several currencies: not mapped
    [InlineData("Discount: (40.00)", "-40.00", null)]
    [InlineData("Discount: 40.00-", "-40.00", null)]
    public async Task AmountFormats_KeepExactValuesAndOnlyPrintedCurrencies(string line, string amount, string? currency)
    {
        // Built as PDF-text words directly: the synthetic PDF writer uses Latin-1 and cannot encode '€'.
        var page = OcrWords.Page(1, ExtractionMethod.PdfText, (330, 400, line, null));
        var (result, _) = await _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.PdfText));
        var money = line.StartsWith("Discount", StringComparison.Ordinal) ? result.PurchaseOrder!.Header.DiscountAmount : result.PurchaseOrder!.Header.GrandTotal;

        Assert.Equal(amount, money!.AmountText);
        Assert.Equal(currency, money.Currency?.Value);
    }

    [Fact]
    public async Task AmbiguousAmountSeparator_RequiresReview()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((330, 400, "Total: 1,375")));

        Assert.Equal([1375m, 1.375m], result.CandidatesFor(PurchaseOrderFields.GrandTotal).Select(candidate => candidate.Value.Money!.Amount));
        Assert.Equal(FieldResolutionOutcome.Ambiguous, result.ResolutionFor(PurchaseOrderFields.GrandTotal)!.Outcome);
    }

    [Theory]
    [InlineData("Please confirm the order date and quote our PO in all correspondence.")]
    [InlineData("Invoice Number: INV-2026-1")]
    [InlineData("Invoice Date: 2026-03-15")]
    [InlineData("Due Date: 2026-05-01")]
    [InlineData("Total Qty: 350")]
    [InlineData("Total weight 12.5 kg")]
    [InlineData("P.O. Box 4711")]
    [InlineData("Shipping 1 25.00 25.00")]
    [InlineData("Deliveries are made via our supplier portal")]
    [InlineData("Terms and Conditions apply")]
    [InlineData("Page 1 of 2")]
    public async Task UnrelatedText_IsNotMistakenForHeaderData(string line)
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, line)));

        Assert.Empty(result.Candidates);
        Assert.Equal(PurchaseOrderExtractionStatus.PartiallyCompleted, result.Status);
    }

    [Fact]
    public async Task OcrWords_ProduceOcrEvidenceWithTheirConfidence()
    {
        var page = OcrWords.Page(1, ExtractionMethod.Ocr,
            (60, 100, "PO Number: PO-77", 0.42), (60, 115, "Order Date: 2026-03-15", 0.96), (330, 400, "Total: 99.90 EUR", null));
        var (result, context) = await _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.Ocr));

        var number = result.SelectedCandidateFor(PurchaseOrderFields.PurchaseOrderNumber)!;
        Assert.Equal("PO-77", result.PurchaseOrder!.Header.PurchaseOrderNumber); // low OCR confidence does not block selection
        Assert.Equal([ExtractionMethod.Ocr], number.Evidence[0].ExtractionMethods);
        Assert.Equal(0.42, number.Evidence[0].OcrConfidence);
        Assert.Null(number.Confidence); // OCR confidence is not used as extraction confidence
        Assert.Equal(ExtractionMethod.Ocr, context.GetWord(number.Evidence[0].Words[0]).ExtractionMethod);

        var total = result.SelectedCandidateFor(PurchaseOrderFields.GrandTotal)!;
        Assert.Null(total.Evidence[0].OcrConfidence); // OCR words without confidence: unknown, not invented
        // Track B: the low-confidence PO number is kept but flagged for review; the unknown-confidence total is not flagged.
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        Assert.Equal(PurchaseOrderFields.PurchaseOrderNumber, Assert.Single(result.Warnings, warning => warning.Code == "Field.LowConfidence").Field);
    }

    [Fact]
    public async Task PdfTextAndOcrOccurrencesOfTheSameValue_ResolveToOneValue()
    {
        var digital = OcrWords.Page(1, ExtractionMethod.PdfText, (60, 100, "PO Number: PO-88", null), (60, 115, "Date: 2026-03-15", null));
        var scanned = OcrWords.Page(2, ExtractionMethod.Ocr, (60, 100, "PO Number: PO-88", 0.9));
        var (result, _) = await _harness.RunAsync(new ExtractedDocument([digital, scanned], ExtractionMethod.PdfText));

        var candidates = result.CandidatesFor(PurchaseOrderFields.PurchaseOrderNumber);
        Assert.Equal([ExtractionMethod.PdfText, ExtractionMethod.Ocr], candidates.Select(candidate => candidate.Evidence[0].ExtractionMethods.Single()));
        Assert.Equal(FieldResolutionOutcome.Resolved, result.ResolutionFor(PurchaseOrderFields.PurchaseOrderNumber)!.Outcome);
        Assert.Equal(1, result.SelectedCandidateFor(PurchaseOrderFields.PurchaseOrderNumber)!.Evidence[0].PageNumber);
    }

    [Fact]
    public async Task UnexpectedStrategyError_FailsTheExtraction_KeepingEarlierCandidates()
    {
        using var harness = new HeaderTestHarness(new ThrowingStrategy());

        var (result, _) = await harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711")));

        Assert.Equal(PurchaseOrderExtractionStatus.Failed, result.Status);
        Assert.Equal("Extraction.UnexpectedError", result.Failure!.Code);
        Assert.DoesNotContain("synthetic secret", result.Failure.Message, StringComparison.Ordinal); // exception messages are not copied
        Assert.Contains(result.Candidates, candidate => candidate.Field == PurchaseOrderFields.PurchaseOrderNumber);
        Assert.Null(result.PurchaseOrder);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        var document = OcrWords.Page(1, ExtractionMethod.PdfText, (60, 100, "PO Number: 4711", null));
        var context = new PurchaseOrderExtractionContext(
            new ExtractedDocument([document], ExtractionMethod.PdfText),
            Smajo.Epicor.POProcessor.Domain.Classification.DocumentClassification.FromPages([Smajo.Epicor.POProcessor.UnitTests.TestSupport.TestComponents.CreateClassifier().Classify(document)]));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _harness.Extractor.ExtractAsync(context, cancellation.Token));
    }

    [Fact]
    public async Task FinishedResults_KeepTheLifecycleRules()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(StandardHeader));

        Assert.Equal(HeaderTestHarness.Now, result.StartedAt);
        Assert.Equal(HeaderTestHarness.Now, result.FinishedAt);
        Assert.Throws<DomainException>(() => result.Start(HeaderTestHarness.Now)); // Completed is final
        Assert.Throws<DomainException>(() => result.Approve(HeaderTestHarness.Now));
    }

    [Fact]
    public async Task Result_RoundTripsThroughTheJsonContract()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(StandardHeader));

        var json = PurchaseOrderExtractionJson.Serialize(result);

        Assert.Equal(json, PurchaseOrderExtractionJson.Serialize(PurchaseOrderExtractionJson.Deserialize(json)));
    }

    [Fact]
    public void DependencyInjection_RegistersTheSevenHeaderStrategies()
    {
        Assert.Equal(
            ["header.identification", "header.dates", "header.terms", "header.currency", "header.amounts", "header.parties", "header.documentType", "header.parties.letterhead"],
            _harness.Strategies.Select(strategy => strategy.Id.Value));
        Assert.IsType<PurchaseOrderHeaderExtractor>(_harness.Extractor);
    }

    public void Dispose() => _harness.Dispose();

    private sealed class ThrowingStrategy : IFieldExtractionStrategy
    {
        public ExtractionStrategyId Id { get; } = new("test.throwing");

        public Task<IReadOnlyList<FieldCandidate>> ProposeCandidatesAsync(PurchaseOrderExtractionContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("synthetic secret");
    }
}
