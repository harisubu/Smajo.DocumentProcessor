namespace Smajo.Epicor.POProcessor.Infrastructure.Storage;

/// <summary>
/// Temporary file storage settings. Bound from the <c>TemporaryStorage</c> configuration section.
/// </summary>
public sealed class TemporaryStorageOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "TemporaryStorage";

    /// <summary>Directory created under the OS temporary folder when <see cref="RootPath"/> is not set.</summary>
    public const string DefaultDirectoryName = "Smajo.Epicor.POProcessor";

    /// <summary>
    /// Directory for temporary files. Defaults to <c>%TEMP%\Smajo.Epicor.POProcessor</c>, which on Windows
    /// inherits the per-user ACL of the profile temp folder. A custom path must be restricted to the service account.
    /// </summary>
    public string? RootPath { get; set; }
}
