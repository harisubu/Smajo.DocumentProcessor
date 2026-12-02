using System.Text.Json.Serialization;

namespace Smajo.Epicor.POProcessor.Domain.Documents;

/// <summary>
/// Identifies how the text of a page was obtained.
/// </summary>
/// <remarks>
/// Serialised by name. The published JSON values are part of the API contract: <c>"PdfText"</c> and <c>"OCR"</c>.
/// <see cref="JsonStringEnumMemberNameAttribute"/> comes from the BCL (System.Text.Json), not a third-party library.
/// </remarks>
public enum ExtractionMethod
{
    /// <summary>Text read directly from the PDF text layer (digitally generated PDFs). JSON value <c>"PdfText"</c>.</summary>
    PdfText = 1,

    /// <summary>
    /// Text recognised from a rendered page image (scanned PDFs) by the local Tesseract engine.
    /// JSON value <c>"OCR"</c>, kept for contract compatibility.
    /// </summary>
    [JsonStringEnumMemberName("OCR")]
    Ocr = 2,
}
