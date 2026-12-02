using Smajo.Epicor.POProcessor.Application.PurchaseOrders;
using Smajo.Epicor.POProcessor.Application.PurchaseOrders.Serialization;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.PurchaseOrders;
using Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders.Header;

namespace Smajo.Epicor.POProcessor.UnitTests.PurchaseOrders;

/// <summary>
/// Field states (Extracted, LowConfidence, Ambiguous, Missing) and the low-OCR-confidence review rule. Synthetic content only.
/// </summary>
public sealed class FieldStateTests : IDisposable
{
    private readonly HeaderTestHarness _harness = new();

    [Fact]
    public async Task ConfidentOcrValues_AreExtracted_AndMissingFieldsAreMissing()
    {
        var (result, _) = await RunOcrAsync(poNumberConfidence: 0.95);

        Assert.Equal(PurchaseOrderExtractionStatus.Completed, result.Status);
        var states = FieldStates.Derive(result).ToDictionary(state => state.Field);
        Assert.Equal(FieldExtractionState.Extracted, states[PurchaseOrderFields.PurchaseOrderNumber].State);
        Assert.Equal(0.95, states[PurchaseOrderFields.PurchaseOrderNumber].OcrConfidence);
        Assert.Equal(FieldExtractionState.Missing, states[PurchaseOrderFields.GrandTotal].State);
        Assert.Null(states[PurchaseOrderFields.GrandTotal].OcrConfidence);
        Assert.DoesNotContain(result.Warnings, warning => warning.Code == FieldStates.LowConfidenceWarningCode);
    }

    [Fact]
    public async Task LowConfidenceOcrValue_IsKeptAsRead_FlaggedWithFieldAndPage_AndRequiresReview()
    {
        var (result, _) = await RunOcrAsync(poNumberConfidence: 0.41);

        Assert.Equal("4711", result.PurchaseOrder!.Header.PurchaseOrderNumber); // never dropped or corrected
        Assert.Equal(PurchaseOrderExtractionStatus.RequiresReview, result.Status);
        var warning = Assert.Single(result.Warnings, item => item.Code == FieldStates.LowConfidenceWarningCode);
        Assert.Equal(PurchaseOrderFields.PurchaseOrderNumber, warning.Field);
        Assert.Equal(1, warning.PageNumber);
        Assert.Contains("0.41", warning.Message, StringComparison.Ordinal);

        var state = Assert.Single(FieldStates.Derive(result), item => item.Field == PurchaseOrderFields.PurchaseOrderNumber);
        Assert.Equal(FieldExtractionState.LowConfidence, state.State);
        Assert.Equal(FieldExtractionState.Extracted, FieldStates.Derive(result).Single(item => item.Field == PurchaseOrderFields.OrderDate).State);
    }

    [Fact]
    public async Task PdfTextValues_HaveNoOcrConfidence_AndAreNeverLowConfidence()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711"), (60, 115, "Order Date: 15.03.2026")));

        var state = FieldStates.Derive(result).Single(item => item.Field == PurchaseOrderFields.PurchaseOrderNumber);
        Assert.Equal(FieldExtractionState.Extracted, state.State);
        Assert.Null(state.OcrConfidence);
    }

    [Fact]
    public async Task ConflictingValues_AreAmbiguous_InTheJsonFieldStates()
    {
        var (result, _) = await _harness.RunAsync(HeaderTestHarness.Pdf((60, 100, "PO Number: 4711"), (60, 300, "PO Number: 4712"), (60, 115, "Order Date: 15.03.2026")));

        var dto = PurchaseOrderExtractionJson.ToDto(result);
        Assert.Equal(FieldExtractionState.Ambiguous, dto.FieldStates!.Single(item => item.Field == "header.purchaseOrderNumber").State);
        Assert.Contains("\"fieldStates\":[", PurchaseOrderExtractionJson.Serialize(result), StringComparison.Ordinal);
    }

    private Task<(PurchaseOrderExtractionResult Result, PurchaseOrderExtractionContext Context)> RunOcrAsync(double poNumberConfidence)
    {
        var page = OcrWords.Page(1, ExtractionMethod.Ocr,
            (60, 100, "PO Number:", 0.95), (125, 100, "4711", poNumberConfidence), (60, 115, "Order Date: 15.03.2026", 0.95));
        return _harness.RunAsync(new ExtractedDocument([page], ExtractionMethod.Ocr));
    }

    public void Dispose() => _harness.Dispose();
}
