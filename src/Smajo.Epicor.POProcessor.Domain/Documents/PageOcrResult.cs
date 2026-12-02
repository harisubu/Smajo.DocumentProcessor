using Smajo.Epicor.POProcessor.Domain.Common;

namespace Smajo.Epicor.POProcessor.Domain.Documents;

/// <summary>Whether OCR was performed on a page.</summary>
public enum PageOcrStatus
{
    /// <summary>The page's classification does not call for OCR (for example a text-based page).</summary>
    NotRequired = 1,

    /// <summary>The page was rendered and recognised. The page may still have no OCR words (nothing legible).</summary>
    Completed = 2,

    /// <summary>OCR was required but failed; see <see cref="PageOcrResult.ErrorCode"/>. PDF-text words are kept.</summary>
    Failed = 3,

    /// <summary>OCR was required but is disabled by configuration.</summary>
    Skipped = 4,
}

/// <summary>Typed reasons for rendering or OCR failures. Serialised by name; safe to expose to API consumers.</summary>
public enum OcrErrorCode
{
    /// <summary>The PDFium native library could not be loaded.</summary>
    RendererUnavailable = 1,

    /// <summary>PDFium could not open the document or render the page.</summary>
    RenderingFailed = 2,

    /// <summary>The page cannot be rendered within the configured pixel limits at the minimum DPI.</summary>
    PageTooLarge = 3,

    /// <summary>Rendering the page would exceed the configured pixel budget for the whole document.</summary>
    DocumentPixelLimitExceeded = 4,

    /// <summary>PDFium and PdfPig disagree about the visible page size, so coordinates could not be aligned.</summary>
    PageGeometryMismatch = 5,

    /// <summary>The Tesseract native library could not be loaded or initialised.</summary>
    EngineUnavailable = 6,

    /// <summary>A configured <c>.traineddata</c> language file is missing or unreadable.</summary>
    LanguageDataMissing = 7,

    /// <summary>Tesseract reported a recognition failure.</summary>
    RecognitionFailed = 8,

    /// <summary>The rendered image is empty, malformed or in an unsupported pixel format.</summary>
    InvalidImage = 9,

    /// <summary>Rendering or recognition of the page exceeded its configured time limit.</summary>
    Timeout = 10,

    /// <summary>A native bitmap or buffer could not be allocated.</summary>
    ResourceAllocationFailed = 11,

    /// <summary>The requested page does not exist in the document.</summary>
    InvalidPageNumber = 12,
}

/// <summary>Pixel format of a rendered page image.</summary>
public enum RasterPixelFormat
{
    /// <summary>8 bits per pixel, grayscale (0 = black, 255 = white).</summary>
    Gray8 = 1,

    /// <summary>32 bits per pixel, byte order B, G, R, A.</summary>
    Bgra32 = 2,
}

/// <summary>Size and resolution of the raster image a page was rendered to for OCR.</summary>
/// <param name="PixelWidth">Image width in pixels (displayed page orientation).</param>
/// <param name="PixelHeight">Image height in pixels.</param>
/// <param name="Dpi">Effective resolution in pixels per inch (may be below the configured DPI for oversized pages).</param>
/// <param name="Format">Pixel format.</param>
public sealed record RasterImageInfo(int PixelWidth, int PixelHeight, double Dpi, RasterPixelFormat Format);

/// <summary>
/// Outcome of OCR processing for one page: status, typed error, raster size and word statistics.
/// Contains no recognised text; it is safe operational metadata.
/// </summary>
public sealed record PageOcrResult
{
    private PageOcrResult(
        PageOcrStatus status,
        OcrErrorCode? errorCode,
        RasterImageInfo? raster,
        string? languages,
        int recognizedWordCount,
        int addedWordCount,
        int duplicateWordCount,
        double? meanConfidence,
        double durationMilliseconds)
    {
        if (recognizedWordCount < 0 || addedWordCount < 0 || duplicateWordCount < 0)
        {
            throw new DomainException("OCR word counts must not be negative.");
        }

        if (addedWordCount + duplicateWordCount > recognizedWordCount)
        {
            throw new DomainException("Added and duplicate OCR words cannot exceed the recognised words.");
        }

        if (meanConfidence is { } confidence && (double.IsNaN(confidence) || confidence is < 0 or > 1))
        {
            throw new DomainException("Mean OCR confidence must be between 0 and 1.");
        }

        if (!double.IsFinite(durationMilliseconds) || durationMilliseconds < 0)
        {
            throw new DomainException("OCR duration must be a non-negative finite number.");
        }

        Status = status;
        ErrorCode = errorCode;
        Raster = raster;
        Languages = languages;
        RecognizedWordCount = recognizedWordCount;
        AddedWordCount = addedWordCount;
        DuplicateWordCount = duplicateWordCount;
        MeanConfidence = meanConfidence;
        DurationMilliseconds = durationMilliseconds;
    }

    /// <summary>OCR was not needed for the page.</summary>
    public static PageOcrResult NotRequired { get; } = new(PageOcrStatus.NotRequired, null, null, null, 0, 0, 0, null, 0);

    /// <summary>OCR was needed but is disabled by configuration.</summary>
    public static PageOcrResult Skipped { get; } = new(PageOcrStatus.Skipped, null, null, null, 0, 0, 0, null, 0);

    public PageOcrStatus Status { get; }

    /// <summary>Set only when <see cref="Status"/> is <see cref="PageOcrStatus.Failed"/>.</summary>
    public OcrErrorCode? ErrorCode { get; }

    /// <summary>The rendered image, when rendering succeeded.</summary>
    public RasterImageInfo? Raster { get; }

    /// <summary>Tesseract language codes used, for example <c>eng</c> or <c>eng+deu</c>.</summary>
    public string? Languages { get; }

    /// <summary>Words returned by the OCR engine (before duplicate removal).</summary>
    public int RecognizedWordCount { get; }

    /// <summary>OCR words added to the page.</summary>
    public int AddedWordCount { get; }

    /// <summary>OCR words dropped because PDF text already contained them at the same position.</summary>
    public int DuplicateWordCount { get; }

    /// <summary>Mean engine confidence (0..1) of the recognised words; null when there were none.</summary>
    public double? MeanConfidence { get; }

    /// <summary>Rendering plus recognition time for the page.</summary>
    public double DurationMilliseconds { get; }

    /// <summary>OCR finished for the page.</summary>
    public static PageOcrResult Completed(
        RasterImageInfo raster,
        string languages,
        int recognizedWordCount,
        int addedWordCount,
        int duplicateWordCount,
        double? meanConfidence,
        double durationMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(raster);
        ArgumentException.ThrowIfNullOrWhiteSpace(languages);
        return new PageOcrResult(
            PageOcrStatus.Completed, null, raster, languages, recognizedWordCount, addedWordCount, duplicateWordCount, meanConfidence, durationMilliseconds);
    }

    /// <summary>OCR failed for the page.</summary>
    public static PageOcrResult Failed(OcrErrorCode errorCode, RasterImageInfo? raster, double durationMilliseconds)
    {
        if (!Enum.IsDefined(errorCode))
        {
            throw new DomainException("Unknown OCR error code.");
        }

        return new PageOcrResult(PageOcrStatus.Failed, errorCode, raster, null, 0, 0, 0, null, durationMilliseconds);
    }
}
