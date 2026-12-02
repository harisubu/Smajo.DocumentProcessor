using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Smajo.Epicor.POProcessor.Application.Documents.Serialization;

namespace Smajo.Epicor.POProcessor.Application.Documents.Processing;

/// <summary>
/// Storage keys and file formats. Keys are generated from ids only (never from client input) and are unique per
/// document and extraction run, so a key is written exactly once.
/// </summary>
public static class DocumentStorageConventions
{
    public const string PdfContentType = "application/pdf";

    /// <summary>The text extraction is stored as gzip-compressed JSON (word lists of large documents are big).</summary>
    public const string TextExtractionContentType = "application/gzip";

    /// <summary>
    /// The JSON options of the API's <c>extract-text</c> response (camelCase, string enums), so the stored artifact has
    /// exactly the documented <see cref="ExtractTextResponse"/> shape.
    /// </summary>
    public static JsonSerializerOptions TextExtractionJsonOptions { get; } = CreateTextOptions();

    /// <summary><c>documents/yyyy/MM/{documentId}/original.pdf</c> (month of upload).</summary>
    public static string OriginalPdfKey(Guid documentId, DateTimeOffset uploadedAt) =>
        string.Create(CultureInfo.InvariantCulture, $"documents/{uploadedAt:yyyy}/{uploadedAt:MM}/{documentId:N}/original.pdf");

    /// <summary><c>documents/yyyy/MM/{documentId}/text-{extractionId}.json.gz</c>, next to the original.</summary>
    public static string TextExtractionKey(string originalPdfKey, Guid extractionId) =>
        string.Create(CultureInfo.InvariantCulture, $"{originalPdfKey[..originalPdfKey.LastIndexOf('/')]}/text-{extractionId:N}.json.gz");

    /// <summary>Writes the text extraction as gzip JSON.</summary>
    public static async Task WriteTextExtractionAsync(Stream target, ExtractTextResponse text, CancellationToken cancellationToken)
    {
        await using var gzip = new GZipStream(target, CompressionLevel.Optimal, leaveOpen: true);
        await JsonSerializer.SerializeAsync(gzip, text, TextExtractionJsonOptions, cancellationToken);
    }

    /// <summary>Reads a stored text extraction.</summary>
    public static async Task<ExtractTextResponse?> ReadTextExtractionAsync(Stream source, CancellationToken cancellationToken)
    {
        await using var gzip = new GZipStream(source, CompressionMode.Decompress, leaveOpen: true);
        return await JsonSerializer.DeserializeAsync<ExtractTextResponse>(gzip, TextExtractionJsonOptions, cancellationToken);
    }

    private static JsonSerializerOptions CreateTextOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary>Background processing settings (section <c>ProcessingQueue</c>).</summary>
public sealed class ProcessingQueueOptions
{
    public const string SectionName = "ProcessingQueue";

    /// <summary>Runs the processing loop in this host (the Worker).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Wait between polls when the queue is empty.</summary>
    public int PollIntervalSeconds { get; set; } = 5;

    /// <summary>A crashed worker's job becomes claimable again after this lease.</summary>
    public int LeaseMinutes { get; set; } = 10;

    /// <summary>Attempts for transient failures (OCR engine unavailable, database errors) before the job fails.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>First retry delay; doubles per attempt.</summary>
    public int RetryDelaySeconds { get; set; } = 30;
}
