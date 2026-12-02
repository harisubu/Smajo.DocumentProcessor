using Smajo.Epicor.POProcessor.Application.Documents;
using Smajo.Epicor.POProcessor.Domain.Classification;
using Smajo.Epicor.POProcessor.Domain.Documents;
using Smajo.Epicor.POProcessor.Domain.Geometry;

namespace Smajo.Epicor.POProcessor.Application.Documents.Serialization;

/// <summary>Maps application results to HTTP response contracts.</summary>
public static class ExtractTextResponseMapper
{
    public static ExtractTextResponse ToResponse(this DocumentTextExtractionResult result)
    {
        var pageClassifications = result.Classification.Pages.ToDictionary(page => page.PageNumber);
        var counts = result.Classification.PageCounts;

        return new ExtractTextResponse(
            result.FileName,
            result.Document.PageCount,
            result.Document.ExtractionMethod,
            result.Document.HasExtractableText,
            CoordinateSystemResponse.VisiblePage,
            result.Document.Pages.Select(page => ToResponse(page, pageClassifications[page.PageNumber])).ToList(),
            NormalizedCoordinateSystemResponse.PageFraction,
            new DocumentClassificationResponse(
                result.Classification.ContentType,
                new PageContentTypeCountsResponse(counts.TextBased, counts.ImageBased, counts.MixedContent, counts.Empty, counts.Unknown)),
            result.Document.ExtractionMethods,
            new DocumentOcrResponse(
                result.Document.Pages.Count(page => page.Ocr.Status == PageOcrStatus.Completed),
                result.Document.Pages.Count(page => page.Ocr.Status == PageOcrStatus.Failed),
                result.Document.Pages.Count(page => page.Ocr.Status == PageOcrStatus.Skipped),
                result.Document.HasOcrFailures),
            PixelCoordinateSystemResponse.RenderedPage);
    }

    private static PageOcrResponse ToResponse(PageOcrResult ocr) =>
        new(
            ocr.Status,
            ocr.ErrorCode,
            ocr.Raster is { } raster ? new RasterImageResponse(raster.PixelWidth, raster.PixelHeight, raster.Dpi, raster.Format) : null,
            ocr.Languages,
            ocr.RecognizedWordCount,
            ocr.AddedWordCount,
            ocr.DuplicateWordCount,
            ocr.MeanConfidence,
            ocr.DurationMilliseconds);

    private static ExtractedPageResponse ToResponse(ExtractedPage page, PageClassification classification) =>
        new(
            page.PageNumber,
            page.Width,
            page.Height,
            page.Rotation,
            page.ExtractionMethod,
            page.Text,
            page.Words.Count,
            page.Words.Select(ToResponse).ToList(),
            ToResponse(page.Geometry.MediaBox),
            ToResponse(page.Geometry.CropBox),
            ToResponse(classification),
            page.Graphics.Images.Select(ToResponse).ToList(),
            page.ExtractionMethods,
            ToResponse(page.Ocr));

    private static ExtractedWordResponse ToResponse(ExtractedWord word) =>
        new(
            word.Text,
            word.X,
            word.Y,
            word.Width,
            word.Height,
            word.Confidence,
            word.IsVisible,
            ToResponse(word.Normalized),
            word.ExtractionMethod,
            word.PixelBounds is { } pixels ? new PixelBoxResponse(pixels.Left, pixels.Top, pixels.Width, pixels.Height) : null);

    private static ExtractedImageResponse ToResponse(ExtractedImage image) =>
        new(image.X, image.Y, image.Width, image.Height, image.PixelWidth, image.PixelHeight, image.IsInline, ToResponse(image.Normalized));

    private static NormalizedBoxResponse? ToResponse(NormalizedBoundingBox? box) =>
        box is null ? null : new NormalizedBoxResponse(box.X, box.Y, box.Width, box.Height, box.IsClipped);

    private static PageBoxResponse ToResponse(PageBox box) => new(box.X0, box.Y0, box.X1, box.Y1);

    private static PageClassificationResponse ToResponse(PageClassification classification)
    {
        var evidence = classification.Evidence;
        return new PageClassificationResponse(
            classification.ContentType,
            classification.Rule,
            new PageContentEvidenceResponse(
                evidence.VisibleWordCount,
                evidence.VisibleCharacterCount,
                evidence.InvisibleWordCount,
                evidence.InvisibleCharacterCount,
                evidence.TextCoverageRatio,
                evidence.TextExtentRatio,
                evidence.ImageCount,
                evidence.LargestImageCoverageRatio,
                evidence.TotalImageCoverageRatio,
                evidence.ImagesInspected,
                evidence.VectorPathCount));
    }
}
