using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Coordinates;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.LineItems;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.TestSupport;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.LineItems;

/// <summary>
/// Phase 6e: OCR-origin words and multi-page tables. Simulated OCR (from the synthetic Epicor forms: taller boxes,
/// small position jitter, per-word confidence and "|" grid glyphs) runs everywhere; the real Tesseract tests run when
/// local language data is configured (<c>POPROCESSOR_TEST_TESSDATA</c>) and are skipped otherwise.
/// </summary>
[Collection(NativeCollection.Name)]
public sealed class LineItemOcrHardeningTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();
    private readonly HeaderTestHarness _harness = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    public static TheoryData<string> Forms => new() { SyntheticEpicorForms.DiscountTaxFileName, SyntheticEpicorForms.MultiPageFileName };

    // Simulated OCR

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task SimulatedOcr_GivesTheSameLineItemsAsPdfText(string form)
    {
        var (digital, digitalContext) = await _harness.RunAsync(Form(form));
        var (ocr, ocrContext) = await _harness.RunAsync(SimulateOcr(digitalContext.Document));

        Assert.Equal(Summaries(digital), Summaries(ocr));
        Assert.Equal(digital.Status, ocr.Status);
        Assert.Equal(digital.Warnings.Select(warning => (warning.Code, warning.Field)), ocr.Warnings.Select(warning => (warning.Code, warning.Field)));
        Assert.Equal(digital.LineItemRows.Select(row => row.Regions.Select(region => region.PageNumber).ToList()), ocr.LineItemRows.Select(row => row.Regions.Select(region => region.PageNumber).ToList()));
        Assert.Contains(ocrContext.Document.Pages.SelectMany(page => page.Words), word => word.Text == "|"); // grid glyphs were present
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task SimulatedOcr_EvidenceReferencesTheOcrWords_WithTheirLowestConfidence(string form)
    {
        var (digital, digitalContext) = await _harness.RunAsync(Form(form));
        var (result, context) = await _harness.RunAsync(SimulateOcr(digitalContext.Document));

        var lineCandidates = result.Candidates.Where(candidate => candidate.Field.LineIndex is not null).ToList();
        Assert.NotEmpty(lineCandidates);
        Assert.All(lineCandidates.SelectMany(candidate => candidate.Evidence), evidence =>
        {
            var words = evidence.Words.Select(context.GetWord).ToList();
            Assert.Equal([ExtractionMethod.Ocr], evidence.ExtractionMethods);
            Assert.DoesNotContain(words, word => LineItemTableDetector.IsRuleGlyph(word.Text));
            Assert.Equal(words.Min(word => word.Confidence), evidence.OcrConfidence);
            Assert.Equal(string.Join(' ', words.Select(word => word.Text)), evidence.SourceText);
        });

        // The same fields were found from the same printed text as with PDF text.
        Assert.Equal(
            digital.Candidates.Where(candidate => candidate.Field.LineIndex is not null).Select(candidate => (candidate.Field.Value, candidate.RawText)).Order(),
            lineCandidates.Select(candidate => (candidate.Field.Value, candidate.RawText)).Order());
    }

    // Multi-page (synthetic three-page form)

    [Fact]
    public async Task MultiPageForm_DescriptionAndReleasesContinueAcrossPageBreaks()
    {
        var (result, _) = await _harness.RunAsync(SyntheticEpicorForms.MultiPage());

        var second = result.PurchaseOrder!.LineItems[1];
        Assert.Equal("Cover plate, aluminium, anodised, black", second.Description);
        var description = result.SelectedCandidateFor(FieldPath.LineItem(1, "description"))!;
        Assert.Equal([1, 2], description.Evidence.Select(evidence => evidence.PageNumber));
        Assert.Equal("Cover plate, aluminium,\nanodised, black", description.RawText);

        // Release 1 is on page 2 under a release header; release 2 continues on page 3 without one: same block, same date.
        Assert.Equal(new DateOnly(2026, 12, 10), second.DeliveryDate);
        var date = result.SelectedCandidateFor(FieldPath.LineItem(1, "deliveryDate"))!;
        Assert.Equal([2, 3], date.Evidence.Select(evidence => evidence.PageNumber));
        Assert.Equal("2026-12-10\n2026-12-10", date.RawText);
        Assert.Equal([1, 2, 3], result.LineItemRows[1].Regions.Select(region => region.PageNumber));
        Assert.Equal(8.00m, second.Quantity); // the ordered quantity, not the 4.00 + 4.00 releases
    }

    [Fact]
    public async Task PageWithoutRepeatedHeader_ContinuesOnlyAtAStrongRowStart()
    {
        (double, double, string)[] header = [(20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price")];
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            [
                .. header,
                (30, 118, "1"), (51, 118, "P-100"), (305, 118, "2.00EA"), (390, 118, "5.00/1"), (485, 118, "10.00"),
                (30, 133, "2"), (51, 133, "P-200"), (305, 133, "1.00EA"), (390, 133, "4.00/1"), (485, 133, "4.00"),
                (37, 780, "Continued on next page"),
            ],
            [
                (37, 40, "12 Example Road"),                 // a number in the line-number column, but no quantity/amount
                (37, 55, "1 of 2"),
                (30, 100, "3"), (51, 100, "P-300"), (305, 100, "3.00EA"), (390, 100, "2.00/1"), (485, 100, "6.00"),
                (51, 113, "Gasket"),
                (400, 150, "Total: 20.00"),
            ]));

        Assert.Equal(["1", "2", "3"], result.PurchaseOrder!.LineItems.Select(line => line.LineNumber));
        Assert.Equal("Gasket", result.PurchaseOrder.LineItems[2].Description);
        var table = LineItemTableDetector.Detect(context)!;
        var second = Assert.Single(table.Segments, segment => segment.PageNumber == 2);
        Assert.True(second.WithoutHeader);
        Assert.Equal(TableEndReason.Totals, second.EndReason);
        Assert.DoesNotContain(table.Lines, line => line.Text.Contains("Example Road", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == "LineItems.UnattachedContinuation"); // letterhead is not continuation text
    }

    [Fact]
    public async Task PageWithoutRepeatedHeader_AfterTotals_IsNotATableContinuation()
    {
        (double, double, string)[] header = [(20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price")];
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            [.. header, (30, 118, "1"), (51, 118, "P-100"), (305, 118, "2.00EA"), (390, 118, "5.00/1"), (485, 118, "10.00"), (400, 150, "Total: 10.00")],
            [(30, 100, "2"), (51, 100, "P-200"), (305, 100, "1.00EA"), (390, 100, "4.00/1"), (485, 100, "4.00")]));

        Assert.Single(result.PurchaseOrder!.LineItems);
    }

    [Fact]
    public async Task GridGlyphs_AreIgnoredForHeaderAndCells()
    {
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (12, 100, "|"), (20, 100, "Line"), (44, 100, "|"), (51, 100, "Part Number/Rev/Description"), (285, 100, "|"), (293, 100, "Order Qty"),
            (378, 100, "|"), (385, 100, "Unit Price"), (468, 100, "|"), (476, 100, "Ext Price"), (540, 100, "|"),
            (12, 110, "|  |  |  |  |  |"),
            (12, 118, "|"), (30, 118, "1"), (44, 118, "|"), (51, 118, "P-100"), (285, 118, "|"), (305, 118, "2.00EA"),
            (378, 118, "|"), (390, 118, "5.00/1"), (468, 118, "|"), (485, 118, "10.00"), (540, 118, "|")));

        var line = Assert.Single(result.PurchaseOrder!.LineItems);
        Assert.Equal("1", line.LineNumber);
        Assert.Equal("P-100", line.ItemCode);
        Assert.Equal(2.00m, line.Quantity);
        Assert.Equal("EA", line.UnitOfMeasure);
        Assert.Equal(5.00m, line.UnitPrice!.Amount);
        Assert.Equal(10.00m, line.LineAmount!.Amount);
        Assert.All(result.Candidates.Where(candidate => candidate.Field.LineIndex is not null).SelectMany(candidate => candidate.Evidence).SelectMany(evidence => evidence.Words),
            word => Assert.NotEqual("|", context.GetWord(word).Text));
    }

    // OCR drops a lone "1": rows and releases are still recognised from their printed numbers, nothing is invented

    [Fact]
    public async Task RowWhoseLineNumberWasNotRead_IsStillARow_WithoutALineNumber()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price"),
            (51, 118, "P-100"), (305, 118, "2.00EA"), (390, 118, "5.00/1"), (485, 118, "10.00"),   // "1" not read
            (51, 131, "Bracket, 50 mm"), (333, 131, "Each"),                                      // continuation: no numbers under two headers
            (30, 146, "2"), (51, 146, "P-200"), (305, 146, "1.00EA"), (390, 146, "4.00/1"), (485, 146, "4.00")));

        Assert.Equal(2, result.PurchaseOrder!.LineItems.Count);
        var first = result.PurchaseOrder.LineItems[0];
        Assert.Null(first.LineNumber);
        Assert.Equal(("P-100", 2.00m, "Bracket, 50 mm"), (first.ItemCode, first.Quantity!.Value, first.Description));
        Assert.Equal("2", result.PurchaseOrder.LineItems[1].LineNumber);

        // D1: the consumer is told which row has no detected line number; its row and evidence are kept.
        var warning = Assert.Single(result.Warnings, item => item.Code == "LineItems.LineNumberMissing");
        Assert.Equal(FieldPath.LineItem(0, "lineNumber"), warning.Field);
        Assert.Empty(result.CandidatesFor(FieldPath.LineItem(0, "lineNumber")));
        Assert.NotEmpty(result.SelectedCandidateFor(FieldPath.LineItem(0, "quantity"))!.Evidence);
        Assert.Equal(2, result.LineItemRows.Count);
    }

    [Fact]
    public async Task LineNumberMergedIntoTheNextCell_IsNotAMissingLineNumber()
    {
        // A single-spaced, non-aligned table: "1 Bracket 100" falls into one cell. The line-number column is not empty, so
        // the missing-line-number rule does not apply and no row with wrong fields is produced.
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (60, 330, "Pos Item Qty Price Total"), (60, 345, "1 Bracket 100 12.50 1,250.00"), (330, 400, "Subtotal: 1,250.00 EUR")));

        Assert.Empty(result.PurchaseOrder!.LineItems);
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == "LineItems.LineNumberMissing");
    }

    [Fact]
    public async Task TextAboveTheFirstRowOfAHeaderlessPage_IsKeptUnattached_WithAWarning()
    {
        (double, double, string)[] header = [(20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price")];
        var (result, context) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            [
                .. header,
                (30, 118, "1"), (51, 118, "P-100"), (305, 118, "2.00EA"), (390, 118, "5.00/1"), (485, 118, "10.00"),
                (51, 131, "Cover plate, aluminium,"),
                (37, 780, "Continued on next page"),
            ],
            [
                (37, 40, "Example Buyer Ltd"),
                (51, 87, "anodised, black"),                                     // the end of line 1's description
                (30, 100, "2"), (51, 100, "P-200"), (305, 100, "1.00EA"), (390, 100, "4.00/1"), (485, 100, "4.00"),
                (400, 150, "Total: 14.00"),
            ]));

        Assert.Equal("Cover plate, aluminium,", result.PurchaseOrder!.LineItems[0].Description); // not attached to any row
        Assert.Null(result.PurchaseOrder.LineItems[1].Description);
        var warning = Assert.Single(result.Warnings, item => item.Code == "LineItems.UnattachedContinuation");
        Assert.Equal(2, warning.PageNumber);
        Assert.Contains("\"anodised, black\"", warning.Message, StringComparison.Ordinal);
        Assert.Null(warning.Field);
        var table = LineItemTableDetector.Detect(context)!;
        var unattached = Assert.Single(table.Lines, line => line.Kind == TableLineKind.UnattachedContinuation);
        Assert.Null(unattached.RowIndex);
        Assert.DoesNotContain(table.Lines, line => line.Text.Contains("Example Buyer", StringComparison.Ordinal)); // letterhead stays outside
    }

    [Fact]
    public async Task OcrMisread_IsKeptAsRead_AndFlaggedByValidation()
    {
        // OCR reads "12.50/1" as "12.50/11" (as Tesseract did on the scanned synthetic form).
        var (digital, digitalContext) = await _harness.RunAsync(SyntheticEpicorForms.DiscountTax());
        var (result, _) = await _harness.RunAsync(SimulateOcr(digitalContext.Document, new Dictionary<string, string> { ["12.50/1"] = "12.50/11" }));

        var line = result.PurchaseOrder!.LineItems[0];
        Assert.Equal(11m, line.PricingQuantity);                                      // the extracted value is not corrected
        Assert.Equal("12.50/11", result.SelectedCandidateFor(FieldPath.LineItem(0, "pricingQuantity"))!.RawText);
        Assert.Equal(112.50m, line.LineAmount!.Amount);

        var issues = result.Validation!.Issues.Where(issue => issue.Severity == ValidationSeverity.Warning).ToList();
        Assert.Equal(["Consistency.LineAmountMismatch", "Consistency.DiscountMismatch"], issues.Select(issue => issue.Code));
        Assert.All(issues, issue => Assert.Equal(0, issue.Field!.LineIndex));
        Assert.Contains("10.00 × 12.50 / 11", issues[0].Message, StringComparison.Ordinal);
        Assert.Equal(ValidationOutcome.PassedWithWarnings, result.Validation.Outcome);
        Assert.Equal(PurchaseOrderExtractionStatus.Completed, digital.Status);
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status); // Phase 6f closure: a mismatch requires review

        // The PDF-text extraction of the same form is consistent.
        Assert.DoesNotContain(digital.Validation!.Issues, issue => issue.Severity != ValidationSeverity.Information);
    }

    [Fact]
    public async Task ReleaseWhoseNumberWasNotRead_IsStillARelease()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf(
            (20, 100, "Line"), (51, 100, "Part Number/Rev/Description"), (293, 100, "Order Qty"), (385, 100, "Unit Price"), (476, 100, "Ext Price"),
            (30, 118, "1"), (51, 118, "P-100"), (305, 118, "2.00EA"), (390, 118, "5.00/1"), (485, 118, "10.00"),
            (184, 135, "Rel"), (228, 135, "Due Date"), (296, 135, "Quantity"), (402, 135, "Tax"),
            (226, 150, "2026-12-01"), (307, 150, "2.00EA"), (402, 150, "No"),                    // "1" not read
            (307, 160, "sqm")));                                                                   // a wrapped unit stays a continuation

        Assert.Equal(new DateOnly(2026, 12, 1), result.PurchaseOrder!.LineItems[0].DeliveryDate);
        Assert.Equal(2.00m, result.PurchaseOrder.LineItems[0].Quantity);
    }

    // Real OCR (Tesseract); skipped without local language data

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task ScannedForm_RealOcr_GivesTheSameLineItemsAsPdfText(string form)
    {
        using var engine = TestComponents.CreateOcrEngine();
        var digitalPdf = Form(form);
        var (digital, digitalContext) = await _harness.RunAsync(digitalPdf);
        var path = _directory.WriteFile("scan.pdf", await SyntheticRaster.ScanAsync(digitalPdf, digitalContext.Document.PageCount, 300));

        var extracted = await TestComponents.CreateExtractor().ExtractAsync(path, CancellationToken);
        var classifier = TestComponents.CreateClassifier();
        var classification = DocumentClassification.FromPages(extracted.Pages.Select(classifier.Classify).ToList());
        var document = await TestComponents.CreateOcrProcessor(TestComponents.CreateRenderer(), engine).ProcessAsync(path, extracted, classification, CancellationToken);
        var (result, context) = await _harness.RunAsync(document);

        // Same rows; and wherever Tesseract read the same printed text as the PDF text layer, the same values. A real
        // misread (for example "12.50/1" read as "12.50/11") is reported, never "corrected".
        Assert.Equal(digital.PurchaseOrder!.LineItems.Count, result.PurchaseOrder!.LineItems.Count);
        var ocrFields = result.Candidates.Where(candidate => candidate.Field.LineIndex is not null).GroupBy(candidate => candidate.Field.Value).ToDictionary(group => group.Key, group => group.ToList());
        var fields = digital.Candidates.Where(candidate => candidate.Field.LineIndex is not null).GroupBy(candidate => candidate.Field.Value).ToList();
        var misreads = new List<string>();
        foreach (var field in fields)
        {
            var printed = field.Select(candidate => candidate.RawText).ToList();
            if (!ocrFields.TryGetValue(field.Key, out var read) || !read.Select(candidate => candidate.RawText).SequenceEqual(printed))
            {
                misreads.Add($"{field.Key}: '{string.Join(" / ", printed)}' read as '{string.Join(" / ", read?.Select(candidate => candidate.RawText) ?? [])}'");
                continue;
            }

            Assert.Equal(field.Select(candidate => candidate.Value), read.Select(candidate => candidate.Value));
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{fields.Count - misreads.Count}/{fields.Count} fields read identically; OCR misreads: {string.Join("; ", misreads)}");
        Assert.True(misreads.Count <= fields.Count / 10, $"Too many OCR misreads: {string.Join("; ", misreads)}");
        Assert.All(result.Candidates.Where(candidate => candidate.Field.LineIndex is not null).SelectMany(candidate => candidate.Evidence), evidence =>
        {
            Assert.Equal([ExtractionMethod.Ocr], evidence.ExtractionMethods);
            Assert.NotNull(evidence.OcrConfidence);
            Assert.Equal(evidence.Words.Select(context.GetWord).Min(word => word.Confidence), evidence.OcrConfidence);
        });
    }

    public void Dispose()
    {
        _harness.Dispose();
        _directory.Dispose();
    }

    private static byte[] Form(string name) => name == SyntheticEpicorForms.DiscountTaxFileName ? SyntheticEpicorForms.DiscountTax() : SyntheticEpicorForms.MultiPage();

    /// <summary>Every line-item value, as text, for comparing two extractions.</summary>
    private static List<string> Summaries(PurchaseOrderExtractionResult result) =>
        result.PurchaseOrder!.LineItems.Select(line => string.Join('|',
            line.LineNumber, line.ItemCode, line.ItemRevision, line.SupplierItemCode, line.Description, line.Quantity, line.UnitOfMeasure,
            line.UnitPrice, line.PricingQuantity, line.DiscountAmount, line.DiscountPercent, line.TaxRatePercent, line.TaxAmount,
            line.LineAmount, line.DeliveryDate)).ToList();

    /// <summary>
    /// OCR-origin words from a PDF-text document, as Tesseract reports them: boxes 1 pt taller at the top and bottom,
    /// a small deterministic position jitter, a confidence per word, and a "|" glyph in every wide gap of a line (the grid
    /// lines of a scanned table).
    /// </summary>
    private static ExtractedDocument SimulateOcr(ExtractedDocument digital, IReadOnlyDictionary<string, string>? misreads = null)
    {
        var normalizer = new PageCoordinateNormalizer();
        var pages = new List<ExtractedPage>();
        foreach (var page in digital.Pages)
        {
            var frame = page.Geometry.VisibleFrame;
            var words = new List<ExtractedWord>();
            ExtractedWord Ocr(string text, double x, double y, double width, double height, double confidence) =>
                new(text, x, y, width, height, confidence, normalizer.Normalize(new SourceRectangle(x, y, width, height), frame), true, ExtractionMethod.Ocr);

            for (var index = 0; index < page.Words.Count; index++)
            {
                var word = page.Words[index];
                if (index > 0)
                {
                    var previous = page.Words[index - 1];
                    if (Math.Abs(previous.Y - word.Y) < 1 && word.X - (previous.X + previous.Width) > 12)
                    {
                        var middle = (previous.X + previous.Width + word.X) / 2;
                        words.Add(Ocr("|", middle - 0.5, word.Y - 2, 1, word.Height + 4, 0.41));
                    }
                }

                var jitterX = ((index * 3) % 3 - 1) * 0.3;
                var jitterY = ((index * 7) % 5 - 2) * 0.2;
                var text = misreads?.GetValueOrDefault(word.Text) ?? word.Text;
                words.Add(Ocr(text, word.X + jitterX, word.Y - 1 + jitterY, word.Width, word.Height + 2, 0.80 + ((index * 13) % 20) / 100d));
            }

            pages.Add(new ExtractedPage(page.PageNumber, page.Geometry, string.Join(' ', words.Select(word => word.Text)), words, PageGraphics.None, ExtractionMethod.Ocr));
        }

        return new ExtractedDocument(pages, ExtractionMethod.Ocr);
    }
}
