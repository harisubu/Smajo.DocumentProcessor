using System.Text;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Smajo.Epicor.POProcessor.TestSupport;

/// <summary>A text run placed at a baseline position (PDF points, origin bottom-left).</summary>
internal sealed record TestText(string Text, double X, double Y, double FontSize = TestPdfFactory.DefaultFontSize);

/// <summary>
/// Generates synthetic PDFs in memory for tests, so no customer documents or binary fixtures are needed.
/// </summary>
internal static class TestPdfFactory
{
    public const double DefaultFontSize = 12;

    /// <summary>A4 width in points.</summary>
    public const double A4Width = 595;

    /// <summary>A4 height in points.</summary>
    public const double A4Height = 842;

    /// <summary>Creates a PDF where each argument describes the text runs of one page.</summary>
    public static byte[] Create(params TestText[][] pages)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        foreach (var texts in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            foreach (var text in texts)
            {
                page.AddText(text.Text, text.FontSize, new PdfPoint(text.X, text.Y), font);
            }
        }

        return builder.Build();
    }

    /// <summary>A one-page synthetic purchase order header.</summary>
    public static byte[] SamplePurchaseOrder() => Create(
    [
        new TestText("PURCHASE ORDER", 72, 760, 16),
        new TestText("PO Number: TEST-0001", 72, 720),
        new TestText("Date: 2026-01-15", 400, 720),
        new TestText("Supplier: Example Components Ltd", 72, 690),
    ]);

    /// <summary>A PDF with a single page that has no text layer (like a scanned page with no OCR).</summary>
    public static byte[] BlankPage() => Create(Array.Empty<TestText>());

    /// <summary>A syntactically valid PDF whose page tree has no pages.</summary>
    public static byte[] ZeroPages()
    {
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [] /Count 0 >>\nendobj\n",
        };

        var content = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var obj in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(content.ToString()));
            content.Append(obj);
        }

        var xrefOffset = Encoding.ASCII.GetByteCount(content.ToString());
        content.Append("xref\n0 3\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            content.Append($"{offset:D10} 00000 n \n");
        }

        content.Append($"trailer\n<< /Size 3 /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(content.ToString());
    }

    /// <summary>Content that starts with a PDF header but is otherwise garbage.</summary>
    public static byte[] Corrupted() =>
        Encoding.ASCII.GetBytes("%PDF-1.7\n" + new string('x', 2048) + "\nthis is not a pdf object graph\n");

    /// <summary>Plain text that is not a PDF at all.</summary>
    public static byte[] NotAPdf() => Encoding.ASCII.GetBytes("Hello, this is a plain text file pretending to be a PDF.");
}
