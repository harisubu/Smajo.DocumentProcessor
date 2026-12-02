namespace Smajo.Epicor.POProcessor.Infrastructure.Rendering;

/// <summary>PDFium deployment settings. Bound from the <c>Pdfium</c> configuration section.</summary>
public sealed class PdfiumOptions
{
    public const string SectionName = "Pdfium";

    /// <summary>The native library file name.</summary>
    public const string LibraryFileName = "pdfium.dll";

    /// <summary>
    /// Directory containing <c>pdfium.dll</c>. Empty (default) uses the copy deployed with the application
    /// (<c>runtimes\win-x64\native</c>, or the application directory for RID-specific publishes).
    /// Override per machine with the environment variable <c>Pdfium__NativeLibraryPath</c>.
    /// </summary>
    public string? NativeLibraryPath { get; set; }
}
