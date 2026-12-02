using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;

namespace Smajo.Epicor.POProcessor.Application.Documents.Serialization;

/// <summary>
/// Text, geometry and classification extracted from every page of an uploaded PDF.
/// </summary>
/// <remarks>
/// Phase 2 and Phase 3 only <b>add</b> members (Phase 2: <see cref="NormalizedCoordinateSystem"/>, <see cref="Classification"/>;
/// Phase 3: <see cref="ExtractionMethods"/>, <see cref="Ocr"/>, <see cref="PixelCoordinateSystem"/>, and OCR members on pages
/// and words). Phase 1 members keep their names and meaning.
/// </remarks>
/// <param name="FileName">Sanitised name of the uploaded file.</param>
/// <param name="PageCount">Total number of pages.</param>
/// <param name="ExtractionMethod">How text was obtained for the document.</param>
/// <param name="HasExtractableText">False when no page has a text layer.</param>
/// <param name="CoordinateSystem">How the original word/image coordinates (x, y, width, height) are expressed.</param>
/// <param name="Pages">Pages in document order.</param>
/// <param name="NormalizedCoordinateSystem">How <c>normalized</c> boxes are expressed.</param>
/// <param name="Classification">Document-level classification derived from the page classifications.</param>
/// <param name="ExtractionMethods">Distinct origins of the words in the document ("PdfText", "OCR").</param>
/// <param name="Ocr">Document-level OCR summary, including whether the result is partial.</param>
/// <param name="PixelCoordinateSystem">How <c>pixelBounds</c> of OCR words are expressed.</param>
public sealed record ExtractTextResponse(
    string FileName,
    int PageCount,
    ExtractionMethod ExtractionMethod,
    bool HasExtractableText,
    CoordinateSystemResponse CoordinateSystem,
    IReadOnlyList<ExtractedPageResponse> Pages,
    NormalizedCoordinateSystemResponse NormalizedCoordinateSystem,
    DocumentClassificationResponse Classification,
    IReadOnlyList<ExtractionMethod> ExtractionMethods,
    DocumentOcrResponse Ocr,
    PixelCoordinateSystemResponse PixelCoordinateSystem);

/// <summary>
/// Coordinate system of the original word and image boxes.
/// </summary>
/// <param name="Origin">Corner of the visible page at (0,0).</param>
/// <param name="YAxis">Direction in which Y increases.</param>
/// <param name="Unit">Unit of all coordinates and sizes.</param>
/// <param name="ReferenceBox">Page box the coordinates are relative to.</param>
/// <param name="RotationApplied">True: the page /Rotate is already applied (the page as displayed).</param>
public sealed record CoordinateSystemResponse(string Origin, string YAxis, string Unit, string ReferenceBox, bool RotationApplied)
{
    /// <summary>PdfPig visible-page space: CropBox-relative, rotation applied, bottom-left origin, Y up, points.</summary>
    public static CoordinateSystemResponse VisiblePage { get; } = new("BottomLeft", "Up", "PdfPoint", "CropBox", true);
}

/// <summary>
/// Coordinate system of <c>normalized</c> boxes.
/// </summary>
public sealed record NormalizedCoordinateSystemResponse(string Origin, string XAxis, string YAxis, string Unit, string ReferenceBox, bool RotationApplied)
{
    /// <summary>Top-left origin, X right, Y down, fractions 0..1 of the displayed CropBox.</summary>
    public static NormalizedCoordinateSystemResponse PageFraction { get; } = new("TopLeft", "Right", "Down", "PageFraction", "CropBox", true);
}

/// <summary>
/// Text, words, images, boxes and classification of one page.
/// </summary>
/// <param name="PageNumber">One-based page number.</param>
/// <param name="Width">Visible page width in points (after rotation).</param>
/// <param name="Height">Visible page height in points (after rotation).</param>
/// <param name="Rotation">Declared page rotation in degrees (0, 90, 180, 270); already reflected in coordinates.</param>
/// <param name="ExtractionMethod">How text was obtained for this page.</param>
/// <param name="Text">Page text in reading order.</param>
/// <param name="WordCount">Number of words.</param>
/// <param name="Words">Words in reading order with bounding boxes.</param>
/// <param name="MediaBox">MediaBox in unrotated PDF user space.</param>
/// <param name="CropBox">CropBox in unrotated PDF user space (the reference box).</param>
/// <param name="Classification">Page content classification with rule and evidence.</param>
/// <param name="Images">Images placed on the page (placement metadata only).</param>
/// <param name="ExtractionMethods">Distinct origins of the page's words ("PdfText", "OCR").</param>
/// <param name="Ocr">OCR outcome for the page (status, typed error code, raster size, counts, duration).</param>
public sealed record ExtractedPageResponse(
    int PageNumber,
    double Width,
    double Height,
    int Rotation,
    ExtractionMethod ExtractionMethod,
    string Text,
    int WordCount,
    IReadOnlyList<ExtractedWordResponse> Words,
    PageBoxResponse MediaBox,
    PageBoxResponse CropBox,
    PageClassificationResponse Classification,
    IReadOnlyList<ExtractedImageResponse> Images,
    IReadOnlyList<ExtractionMethod> ExtractionMethods,
    PageOcrResponse Ocr);

/// <summary>A page box: lower-left (x0, y0) and upper-right (x1, y1) in points.</summary>
public sealed record PageBoxResponse(double X0, double Y0, double X1, double Y1);

/// <summary>
/// A word and its bounding boxes.
/// </summary>
/// <param name="Text">Word text.</param>
/// <param name="X">Left edge (original coordinates).</param>
/// <param name="Y">Bottom edge (original coordinates).</param>
/// <param name="Width">Box width (original coordinates).</param>
/// <param name="Height">Box height (original coordinates).</param>
/// <param name="Confidence">OCR confidence (0..1); null for PDF text extraction.</param>
/// <param name="IsVisible">False for invisible text (render mode 3/7), e.g. an OCR layer over a scan.</param>
/// <param name="Normalized">Normalised box; null if the word lies entirely outside the visible page.</param>
/// <param name="ExtractionMethod">Origin of the word: "PdfText" or "OCR".</param>
/// <param name="PixelBounds">OCR words only: box in the rendered page image (see the page's <c>ocr.raster</c>).</param>
public sealed record ExtractedWordResponse(
    string Text,
    double X,
    double Y,
    double Width,
    double Height,
    double? Confidence,
    bool IsVisible,
    NormalizedBoxResponse? Normalized,
    ExtractionMethod ExtractionMethod,
    PixelBoxResponse? PixelBounds);

/// <summary>Placement of an image (image data is not returned).</summary>
public sealed record ExtractedImageResponse(
    double X,
    double Y,
    double Width,
    double Height,
    int? PixelWidth,
    int? PixelHeight,
    bool IsInline,
    NormalizedBoxResponse? Normalized);

/// <summary>A box in normalised page space (see <see cref="NormalizedCoordinateSystemResponse"/>).</summary>
public sealed record NormalizedBoxResponse(double X, double Y, double Width, double Height, bool IsClipped);

/// <summary>Page classification result.</summary>
public sealed record PageClassificationResponse(PageContentType ContentType, PageClassificationRule Rule, PageContentEvidenceResponse Evidence);

/// <summary>Signals used for a page classification (ratios are fractions of the visible page area).</summary>
public sealed record PageContentEvidenceResponse(
    int VisibleWordCount,
    int VisibleCharacterCount,
    int InvisibleWordCount,
    int InvisibleCharacterCount,
    double TextCoverageRatio,
    double TextExtentRatio,
    int ImageCount,
    double LargestImageCoverageRatio,
    double TotalImageCoverageRatio,
    bool ImagesInspected,
    int? VectorPathCount);

/// <summary>Document classification derived from the page classifications.</summary>
public sealed record DocumentClassificationResponse(DocumentContentType ContentType, PageContentTypeCountsResponse PageCounts);

/// <summary>Number of pages per page content type.</summary>
public sealed record PageContentTypeCountsResponse(int TextBased, int ImageBased, int MixedContent, int Empty, int Unknown);

/// <summary>Coordinate system of <c>pixelBounds</c>: the rendered (upright) page image, top-left origin, Y down, pixels.</summary>
public sealed record PixelCoordinateSystemResponse(string Origin, string XAxis, string YAxis, string Unit, string ReferenceBox, bool RotationApplied)
{
    public static PixelCoordinateSystemResponse RenderedPage { get; } = new("TopLeft", "Right", "Down", "Pixel", "CropBox", true);
}

/// <summary>A box in rendered-image pixels.</summary>
public sealed record PixelBoxResponse(int X, int Y, int Width, int Height);

/// <summary>Document-level OCR summary.</summary>
/// <param name="PagesCompleted">Pages on which OCR completed.</param>
/// <param name="PagesFailed">Pages on which OCR was required but failed (their PDF text, if any, is still returned).</param>
/// <param name="PagesSkipped">Pages that needed OCR while OCR is disabled.</param>
/// <param name="IsPartial">True when at least one page failed OCR: the response is complete for every other page.</param>
public sealed record DocumentOcrResponse(int PagesCompleted, int PagesFailed, int PagesSkipped, bool IsPartial);

/// <summary>OCR outcome for one page. Contains no recognised text.</summary>
/// <param name="Status">NotRequired, Completed, Failed or Skipped.</param>
/// <param name="ErrorCode">Typed error when <paramref name="Status"/> is Failed, for example "Timeout" or "PageTooLarge".</param>
/// <param name="Raster">Rendered image size and resolution, when rendering succeeded.</param>
/// <param name="Languages">Tesseract languages used, for example "eng".</param>
/// <param name="RecognizedWordCount">Words returned by the OCR engine.</param>
/// <param name="AddedWordCount">OCR words added to the page.</param>
/// <param name="DuplicateWordCount">OCR words dropped because the PDF text already had them at the same position.</param>
/// <param name="MeanConfidence">Mean OCR engine confidence (0..1) of the recognised words.</param>
/// <param name="DurationMs">Rendering plus recognition time.</param>
public sealed record PageOcrResponse(
    PageOcrStatus Status,
    OcrErrorCode? ErrorCode,
    RasterImageResponse? Raster,
    string? Languages,
    int RecognizedWordCount,
    int AddedWordCount,
    int DuplicateWordCount,
    double? MeanConfidence,
    double DurationMs);

/// <summary>Size, resolution and pixel format of a rendered page image.</summary>
public sealed record RasterImageResponse(int PixelWidth, int PixelHeight, double Dpi, RasterPixelFormat Format);
