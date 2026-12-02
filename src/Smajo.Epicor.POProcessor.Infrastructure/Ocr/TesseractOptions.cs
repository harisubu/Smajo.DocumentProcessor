namespace Smajo.Epicor.POProcessor.Infrastructure.Ocr;

/// <summary>Tesseract page segmentation modes supported by this application (subset of Tesseract's PSM values).</summary>
public enum TesseractPageSegmentationMode
{
    /// <summary>PSM 3: fully automatic page segmentation (no orientation detection). Default; suits full PO pages.</summary>
    Auto = 3,

    /// <summary>PSM 4: a single column of text of variable sizes.</summary>
    SingleColumn = 4,

    /// <summary>PSM 6: a single uniform block of text.</summary>
    SingleBlock = 6,

    /// <summary>PSM 11: as much text as possible in no particular order (sparse forms).</summary>
    SparseText = 11,
}

/// <summary>
/// Local Tesseract settings. Bound from the <c>Tesseract</c> configuration section and validated at startup when
/// <c>Ocr:Enabled</c> is true. Language data is never downloaded: every configured language must be installed.
/// </summary>
public sealed class TesseractOptions
{
    public const string SectionName = "Tesseract";

    /// <summary>Native Tesseract library file name (from the TesseractOCR 5.5.2 package).</summary>
    public const string LibraryFileName = "tesseract55.dll";

    /// <summary>Native Leptonica library that Tesseract depends on.</summary>
    public const string LeptonicaFileName = "leptonica-1.85.0.dll";

    public const string DefaultDataPath = "tessdata";
    public const string DefaultLanguages = "eng";
    public const int DefaultPageTimeoutSeconds = 60;

    /// <summary>
    /// Directory containing the <c>&lt;language&gt;.traineddata</c> files. Relative paths are resolved against the
    /// application directory. Override per machine with <c>Tesseract__DataPath</c>.
    /// </summary>
    public string DataPath { get; set; } = DefaultDataPath;

    /// <summary>Tesseract language codes joined by '+', for example <c>eng</c> or <c>eng+deu</c>.</summary>
    public string Languages { get; set; } = DefaultLanguages;

    public TesseractPageSegmentationMode PageSegmentationMode { get; set; } = TesseractPageSegmentationMode.Auto;

    /// <summary>
    /// Directory containing <c>tesseract55.dll</c> and <c>leptonica-1.85.0.dll</c>. Empty (default) uses the
    /// <c>x64</c>/<c>x86</c> folder deployed with the application. Override with <c>Tesseract__NativeLibraryPath</c>.
    /// </summary>
    public string? NativeLibraryPath { get; set; }

    /// <summary>Maximum recognition time for one page, enforced through Tesseract's cancel callback.</summary>
    public int PageTimeoutSeconds { get; set; } = DefaultPageTimeoutSeconds;

    public TimeSpan PageTimeout => TimeSpan.FromSeconds(PageTimeoutSeconds);

    /// <summary>The individual language codes.</summary>
    public IReadOnlyList<string> LanguageCodes => Languages.Split('+', StringSplitOptions.TrimEntries);

    /// <summary><see cref="DataPath"/> as an absolute path.</summary>
    public string ResolvedDataPath => Path.GetFullPath(DataPath, AppContext.BaseDirectory);
}
