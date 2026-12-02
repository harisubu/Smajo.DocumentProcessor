namespace Smajo.Epicor.POProcessor.TestSupport;

/// <summary>
/// Synthetic Epicor-style purchase orders (Helvetica, invented parties and values only), generated deterministically.
/// The committed fixtures <c>SyntheticEpicor_DiscountTax.pdf</c> and <c>SyntheticEpicor_MultiPage.pdf</c> are exactly
/// these bytes (checked by a test; regenerate with <c>POPROCESSOR_REGENERATE_FIXTURES=1</c>).
/// </summary>
/// <remarks>
/// Layout follows the Epicor form: a "Line | Part Number/Rev/Description | Order Qty | Unit Price | … | Ext Price" header
/// repeated before every line, numbers right-aligned under their headers, glued quantity and unit ("10.00EA"), prices
/// with a pricing quantity ("12.50/1"), a "- Shipping Release Requirement -" separator and a release sub-table.
/// Values are consistent: net amount = quantity × unit price − discount, tax = net × rate, the lines and taxes sum to the
/// totals, and release quantities sum to the line quantity.
/// </remarks>
internal static class SyntheticEpicorForms
{
    public const string DiscountTaxFileName = "SyntheticEpicor_DiscountTax.pdf";
    public const string MultiPageFileName = "SyntheticEpicor_MultiPage.pdf";

    private const double TableFont = 8;
    private const double FormFont = 9;

    /// <summary>
    /// One page, three lines, with Disc % / Discount / Tax % / Tax / Curr columns:
    /// <list type="number">
    /// <item>HX-100: 10.00 × 12.50 = 125.00, 10 % discount 12.50 → 112.50, tax 20 % 22.50, EUR; wrapped description;
    /// one release dated 11/20/2026.</item>
    /// <item>WS-200: 4.00 × 25.00 = 100.00, discount 5.00 (no percentage printed) → 95.00, tax 20 % 19.00, EUR; two
    /// releases with different dates (11/20/2026, 12/18/2026).</item>
    /// <item>BR-300: 2.00 × 150.00 = 300.00, no discount, tax 10 % 30.00, EUR; two releases both dated 12/15/2026.</item>
    /// </list>
    /// Totals: lines 507.50, tax 71.50, total 579.00 EUR.
    /// </summary>
    public static byte[] DiscountTax()
    {
        var builder = new RawPdfBuilder();
        var page = builder.AddPage();
        Letterhead(page, 1, 1, "900101");
        Text(page, 235, 200, "Order Date:11/23/2026", FormFont);

        // Columns: (left x, header text); numbers are right-aligned to the header's right edge.
        (double X, string Text)[] columns =
        [
            (20, "Line"), (50, "Part Number/Rev/Description"), (190, "Order Qty"), (245, "Unit Price"), (300, "Disc %"),
            (345, "Discount"), (396, "Tax %"), (439, "Tax"), (472, "Curr"), (508, "Ext Price"),
        ];
        double Right(int column) => columns[column].X + Width(columns[column].Text, TableFont);

        void Header(double top)
        {
            foreach (var (x, text) in columns)
            {
                Text(page, x, top, text, TableFont);
            }
        }

        void Row(double top, string line, string part, string quantity, string price, string? discountPercent, string? discount, string taxPercent, string tax, string amount)
        {
            RightText(page, Right(0), top, line);
            Text(page, 50, top, part, TableFont);
            RightText(page, Right(2), top, quantity);
            RightText(page, Right(3), top, price);
            if (discountPercent is not null)
            {
                RightText(page, Right(4), top, discountPercent);
            }

            if (discount is not null)
            {
                RightText(page, Right(5), top, discount);
            }

            RightText(page, Right(6), top, taxPercent);
            RightText(page, Right(7), top, tax);
            Text(page, 472, top, "EUR", TableFont);
            RightText(page, Right(9), top, amount);
        }

        Header(240);
        Row(258, "1", "HX-100", "10.00EA", "12.50/1", "10%", "12.50", "20%", "22.50", "112.50");
        Text(page, 50, 270, "Hex bolt M8 x 40, zinc plated,", TableFont);
        Text(page, 190, 270, "Each", TableFont);
        Text(page, 50, 280, "DIN 933, box of 50", TableFont);
        Releases(page, 293, ("1", "11/20/2026", "10.00EA"));

        Header(345);
        Row(363, "2", "WS-200", "4.00EA", "25.00/1", null, "5.00", "20%", "19.00", "95.00");
        Text(page, 50, 375, "Washer set, stainless", TableFont);
        Text(page, 190, 375, "Each", TableFont);
        Releases(page, 388, ("1", "11/20/2026", "2.00EA"), ("2", "12/18/2026", "2.00EA"));

        Header(453);
        Row(471, "3", "BR-300", "2.00EA", "150.00/1", null, null, "10%", "30.00", "300.00");
        Text(page, 50, 483, "Mounting bracket, steel", TableFont);
        Text(page, 190, 483, "Each", TableFont);
        Releases(page, 496, ("1", "12/15/2026", "1.00EA"), ("2", "12/15/2026", "1.00EA"));

        Totals(page, 580, "507.50", "71.50", "579.00");
        return builder.Build();
    }

    /// <summary>
    /// Three pages, Epicor columns, repeated letterhead and header on every page:
    /// <list type="bullet">
    /// <item>Page 1: line 1 AX-10 (6.00 × 15.00 = 90.00, one release 2026-12-01); line 2 CV-20 (8.00 × 12.50 = 100.00)
    /// whose description wraps onto page 2.</item>
    /// <item>Page 2: the rest of line 2's description, its release sub-table and release 1 (2026-12-10, 4.00).</item>
    /// <item>Page 3: release 2 of line 2 (2026-12-10, 4.00) without a repeated release header; line 3 GS-30
    /// (10.00 × 3.00 = 30.00, one release 2026-12-20); totals 220.00 EUR.</item>
    /// </list>
    /// </summary>
    public static byte[] MultiPage()
    {
        var builder = new RawPdfBuilder();
        (double X, string Text)[] columns = [(20, "Line"), (51, "Part Number/Rev/Description"), (293, "Order Qty"), (385, "Unit Price"), (476, "Ext Price")];
        double Right(int column) => columns[column].X + Width(columns[column].Text, FormFont);

        RawPdfPage NewPage(int number)
        {
            var page = builder.AddPage();
            Letterhead(page, number, 3, "900102");
            foreach (var (x, text) in columns)
            {
                Text(page, x, 200, text, FormFont);
            }

            return page;
        }

        void Row(RawPdfPage page, double top, string line, string part, string quantity, string price, string amount)
        {
            RightText(page, Right(0), top, line, FormFont);
            Text(page, 51, top, part, FormFont);
            RightText(page, Right(2), top, quantity, FormFont);
            RightText(page, Right(3), top, price, FormFont);
            RightText(page, Right(4), top, amount, FormFont);
        }

        var first = NewPage(1);
        Text(first, 235, 170, "Order Date:2026-11-23", FormFont);
        Row(first, 220, "1", "AX-10", "6.00EA", "15.00/1", "90.00");
        Text(first, 51, 233, "Axle, 20 mm", FormFont);
        Releases(first, 247, FormFont, ("1", "2026-12-01", "6.00EA"));
        Row(first, 310, "2", "CV-20", "8.00EA", "12.50/1", "100.00");
        Text(first, 51, 323, "Cover plate, aluminium,", FormFont);
        Text(first, 37, 800, "POForm:001:00", 6);

        var second = NewPage(2);
        Text(second, 51, 218, "anodised, black", FormFont);
        Releases(second, 232, FormFont, ("1", "2026-12-10", "4.00EA"));
        Text(second, 37, 800, "POForm:001:00", 6);

        var third = NewPage(3);
        ReleaseRow(third, 218, FormFont, ("2", "2026-12-10", "4.00EA"));
        Row(third, 240, "3", "GS-30", "10.00EA", "3.00/1", "30.00");
        Text(third, 51, 253, "Gasket set", FormFont);
        Releases(third, 267, FormFont, ("1", "2026-12-20", "10.00EA"));
        Totals(third, 360, "220.00", "0.00", "220.00");
        return builder.Build();
    }

    private static void Letterhead(RawPdfPage page, int number, int pages, string poNumber)
    {
        Text(page, 37, 40, "Example Buyer Ltd", FormFont);
        Text(page, 37, 51, "1 Sample Street", FormFont);
        Text(page, 37, 62, "10115 Sample City", FormFont);
        Text(page, 37, 73, "Germany", FormFont);
        Text(page, 37, 115, $"PO Number: {poNumber}", FormFont);
        Text(page, 243, 115, "Purchase Order", FormFont);
        Text(page, 487, 115, $"Page: {number} of {pages}", FormFont);
        if (number == 1)
        {
            Text(page, 35, 140, "Vendor:", FormFont);
            Text(page, 293, 140, "Ship To:", FormFont);
            Text(page, 57, 155, "Example Supplier GmbH", FormFont);
            Text(page, 303, 155, "Example Buyer Ltd", FormFont);
        }
    }

    private static void Releases(RawPdfPage page, double top, params (string Number, string Date, string Quantity)[] releases) =>
        Releases(page, top, TableFont, releases);

    private static void Releases(RawPdfPage page, double top, double size, params (string Number, string Date, string Quantity)[] releases)
    {
        Text(page, 18, top, "- Shipping Release Requirement -", size);
        Text(page, 184, top + 15, "Rel", size);
        Text(page, 228, top + 15, "Due Date", size);
        Text(page, 296, top + 15, "Quantity", size);
        Text(page, 402, top + 15, "Tax", size);
        for (var index = 0; index < releases.Length; index++)
        {
            ReleaseRow(page, top + 30 + (index * 13), size, releases[index]);
        }
    }

    private static void ReleaseRow(RawPdfPage page, double top, double size, (string Number, string Date, string Quantity) release)
    {
        Text(page, 192, top, release.Number, size);
        Text(page, 226, top, release.Date, size);
        Text(page, 307, top, release.Quantity, size);
        Text(page, 402, top, "No", size);
    }

    private static void Totals(RawPdfPage page, double top, string lines, string tax, string total)
    {
        Text(page, 81, top, "Buyer: Alex Example", FormFont);
        Text(page, 364, top, $"Line(s) Subtotal: {lines}", FormFont);
        Text(page, 336, top + 14, "Misc. Charge Subtotal: 0.00", FormFont);
        Text(page, 378, top + 28, $"Tax Subtotal: {tax}", FormFont);
        Text(page, 412, top + 42, $"Total: {total} EUR", FormFont);
    }

    private static void Text(RawPdfPage page, double x, double top, string text, double size) => page.DisplayText(text, x, top, size);

    private static void RightText(RawPdfPage page, double right, double top, string text, double size = TableFont) =>
        page.DisplayText(text, right - Width(text, size), top, size);

    /// <summary>Helvetica advance width of <paramref name="text"/> at <paramref name="size"/> points.</summary>
    public static double Width(string text, double size) => text.Sum(character => character switch
    {
        >= ' ' and <= '~' => Widths[character - ' '],
        _ => 556,
    }) * size / 1000;

    private static readonly int[] Widths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556,
        556, 556, 278, 278, 584, 584, 584, 556, 1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, 333, 556, 556, 500, 556, 556, 278, 556,
        556, 222, 222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];
}
