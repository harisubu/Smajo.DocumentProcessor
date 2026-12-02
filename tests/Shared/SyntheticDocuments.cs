
namespace Smajo.Epicor.POProcessor.TestSupport;

/// <summary>Synthetic purchase-order-like content for OCR tests (invented values only).</summary>
internal static class SyntheticDocuments
{
    public const string PoNumber = "PO-2026-00417";
    public const string CustomerName = "Northwind Traders Ltd";
    public const string OrderDate = "2026-03-15";
    public const string Total = "1,375.00";

    /// <summary>
    /// Draws a one-page purchase order on <paramref name="page"/> (upright as displayed, whatever its rotation):
    /// title, header fields, a three-row table with the value 100 in two rows, a total, and text from 8 to 24 pt.
    /// </summary>
    public static RawPdfPage PurchaseOrder(RawPdfPage page)
    {
        page.DisplayText("PURCHASE ORDER", 60, 70, 24)
            .DisplayText($"PO Number: {PoNumber}", 60, 120, 12)
            .DisplayText($"Customer: {CustomerName}", 60, 145, 12)
            .DisplayText($"Order Date: {OrderDate}", 60, 170, 12)
            .DisplayText("Item", 60, 220, 12).DisplayText("Description", 130, 220, 12).DisplayText("Qty", 330, 220, 12).DisplayText("Price", 420, 220, 12)
            .DisplayText("1001", 60, 245, 12).DisplayText("Bracket", 130, 245, 12).DisplayText("100", 330, 245, 12).DisplayText("12.50", 420, 245, 12)
            .DisplayText("1002", 60, 270, 12).DisplayText("Hexbolt", 130, 270, 12).DisplayText("250", 330, 270, 12).DisplayText("0.40", 420, 270, 12)
            .DisplayText("1003", 60, 295, 12).DisplayText("Washer", 130, 295, 12).DisplayText("100", 330, 295, 12).DisplayText("0.05", 420, 295, 12)
            .DisplayText($"Total: {Total}", 330, 340, 14)
            .DisplayText("Small print terms apply", 60, 400, 8);
        return page;
    }

    public static byte[] PurchaseOrderPdf(int rotation = 0)
    {
        var builder = new RawPdfBuilder();
        PurchaseOrder(builder.AddPage().WithRotation(rotation));
        return builder.Build();
    }

    /// <summary>
    /// An image-only "scan" of <see cref="PurchaseOrderPdf"/>: each page is a full-page raster without a text layer.
    /// With <paramref name="rotation"/> the raster is placed upright on a page with that /Rotate.
    /// </summary>
    public static async Task<byte[]> ScannedPurchaseOrderAsync(int pageCount = 1, int rotation = 0, int dpi = 200, bool withInvisibleTextLayer = false)
    {
        var raster = await SyntheticRaster.RenderAsync(PurchaseOrderPdf(rotation), 1, dpi);
        var builder = new RawPdfBuilder();
        for (var index = 0; index < pageCount; index++)
        {
            var page = builder.AddPage().WithRotation(rotation).FullPageScan(raster);
            if (withInvisibleTextLayer)
            {
                // A searchable-PDF style text layer (render mode 3) exactly over the scanned PO number.
                page.Content.Append(System.Globalization.CultureInfo.InvariantCulture, $"BT /F1 12 Tf 3 Tr 60 {TestPdfFactory.A4Height - 120} Td (PO Number: {PoNumber}) Tj ET\n");
            }
        }

        return builder.Build();
    }

    /// <summary>
    /// A mixed-content page: a digital paragraph (PDF text) at the top and a scanned area covering about a third of the
    /// page. The scan contains new content (a table with the value 100 in two rows and a total) and also repeats the
    /// digital heading, so OCR sees both new and already-known text.
    /// </summary>
    public static async Task<byte[]> MixedPurchaseOrderAsync(int dpi = 200)
    {
        var scanned = await SyntheticRaster.TextSnippetAsync(
            475,
            260,
            dpi,
            ("Scanned delivery note", 10, 30, 14),
            ("Item", 10, 70, 12), ("Qty", 200, 70, 12),
            ("2001", 10, 100, 12), ("100", 200, 100, 12),
            ("2002", 10, 130, 12), ("100", 200, 130, 12),
            ("Grand Total 4,560.00", 10, 180, 12));

        var builder = new RawPdfBuilder();
        builder.AddPage()
            .DisplayText("Framework agreement purchase order", 60, 60, 14)
            .DisplayText($"Order {PoNumber} for {CustomerName}", 60, 90, 12)
            .DisplayText("Delivery address: Warehouse 7, Example Street 12, Sample City", 60, 110, 12)
            .DisplayText("Contact: Purchasing Department, phone 000-0000", 60, 130, 12)
            .DisplayImage(scanned, 60, 400, 475, 260)
            // The digital heading is drawn again inside the scanned area, so OCR reads it twice over identical PDF text.
            .DisplayText("Duplicate heading 7788", 70, 690, 12);
        return builder.Build();
    }
}
