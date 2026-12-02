namespace Smajo.Epicor.POProcessor.Application.Documents;

/// <summary>
/// Limits applied to uploaded documents. Bound from the <c>DocumentProcessing</c> configuration section.
/// </summary>
public sealed class DocumentProcessingOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "DocumentProcessing";

    /// <summary>Default maximum upload size: 20 MiB.</summary>
    public const long DefaultMaxFileSizeBytes = 20L * 1024 * 1024;

    /// <summary>Default maximum number of pages processed per document.</summary>
    public const int DefaultMaxPageCount = 200;

    /// <summary>Default processing time limit in seconds.</summary>
    public const int DefaultProcessingTimeoutSeconds = 60;

    /// <summary>Maximum accepted file size in bytes.</summary>
    public long MaxFileSizeBytes { get; set; } = DefaultMaxFileSizeBytes;

    /// <summary>Maximum number of pages; larger documents are rejected.</summary>
    public int MaxPageCount { get; set; } = DefaultMaxPageCount;

    /// <summary>Maximum time allowed for extracting one document.</summary>
    public int ProcessingTimeoutSeconds { get; set; } = DefaultProcessingTimeoutSeconds;

    /// <summary>Extensions accepted when <see cref="AllowedExtensions"/> is not configured.</summary>
    public static IReadOnlyList<string> DefaultAllowedExtensions { get; } = [".pdf"];

    /// <summary>Content types accepted when <see cref="AllowedContentTypes"/> is not configured.</summary>
    public static IReadOnlyList<string> DefaultAllowedContentTypes { get; } = ["application/pdf"];

    /// <summary>
    /// Accepted file extensions (case-insensitive, including the dot). Empty means <see cref="DefaultAllowedExtensions"/>.
    /// </summary>
    /// <remarks>Starts empty because the configuration binder appends to, rather than replaces, pre-populated arrays.</remarks>
    public string[] AllowedExtensions { get; set; } = [];

    /// <summary>
    /// Accepted declared content types (case-insensitive). Empty means <see cref="DefaultAllowedContentTypes"/>.
    /// </summary>
    public string[] AllowedContentTypes { get; set; } = [];

    /// <summary>Processing timeout as a <see cref="TimeSpan"/>.</summary>
    public TimeSpan ProcessingTimeout => TimeSpan.FromSeconds(ProcessingTimeoutSeconds);
}
