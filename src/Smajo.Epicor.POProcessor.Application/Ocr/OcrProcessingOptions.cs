using Smajo.Epicor.POProcessor.Domain.Classification;

namespace Smajo.Epicor.POProcessor.Application.Ocr;

/// <summary>
/// OCR pipeline policy. Bound from the <c>Ocr</c> configuration section and validated at startup.
/// Engine-specific settings (language data location, languages) live in the <c>Tesseract</c> section.
/// </summary>
public sealed class OcrProcessingOptions
{
    public const string SectionName = "Ocr";

    public const int DefaultMaxConcurrentPages = 2;
    public const double DefaultDuplicateMinimumOverlapRatio = 0.5;
    public const double DefaultDuplicateMinimumTextSimilarity = 0.8;
    public const double DefaultPageSizeTolerancePoints = 1.0;

    /// <summary>Page types sent to OCR when <see cref="PageContentTypes"/> is not configured.</summary>
    public static IReadOnlyList<PageContentType> DefaultPageContentTypes { get; } = [PageContentType.ImageBased, PageContentType.MixedContent];

    /// <summary>When false, pages that would need OCR are reported with status <c>Skipped</c>.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Phase 2 page classifications that trigger OCR. Empty means <see cref="DefaultPageContentTypes"/>.
    /// <c>TextBased</c> is never needed; <c>Unknown</c> may be added for documents whose images cannot be inspected.
    /// </summary>
    /// <remarks>Starts empty because the configuration binder appends to, rather than replaces, pre-populated arrays.</remarks>
    public PageContentType[] PageContentTypes { get; set; } = [];

    /// <summary>
    /// OCR words below this engine confidence (0..1) are not added. The default 0 keeps every recognised word, so no
    /// content is silently lost; consumers can filter on the per-word confidence.
    /// </summary>
    public double MinimumWordConfidence { get; set; }

    /// <summary>
    /// Maximum pages rendered and recognised at the same time across all requests. Bounds peak memory (one bitmap per
    /// slot) and the number of Tesseract engine instances.
    /// </summary>
    public int MaxConcurrentPages { get; set; } = DefaultMaxConcurrentPages;

    /// <summary>Box overlap (intersection over the smaller box) above which an OCR word may duplicate a PDF-text word.</summary>
    public double DuplicateMinimumOverlapRatio { get; set; } = DefaultDuplicateMinimumOverlapRatio;

    /// <summary>Text similarity (1 − edit distance / length) above which overlapping words are considered the same.</summary>
    public double DuplicateMinimumTextSimilarity { get; set; } = DefaultDuplicateMinimumTextSimilarity;

    /// <summary>Allowed difference between the PDFium and PdfPig visible page size before a page fails with <c>PageGeometryMismatch</c>.</summary>
    public double PageSizeTolerancePoints { get; set; } = DefaultPageSizeTolerancePoints;
}
