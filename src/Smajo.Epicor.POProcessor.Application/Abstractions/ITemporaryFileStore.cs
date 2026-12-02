namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// Creates private, short-lived files on local storage for processing uploaded documents.
/// </summary>
public interface ITemporaryFileStore
{
    /// <summary>
    /// Creates a new empty temporary file with a random name that is accessible only to the current process user.
    /// </summary>
    /// <param name="extension">File extension including the leading dot, for example <c>.pdf</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A handle that deletes the file when disposed.</returns>
    Task<ITemporaryFile> CreateAsync(string extension, CancellationToken cancellationToken);
}

/// <summary>
/// A temporary file that is deleted when the handle is disposed.
/// </summary>
public interface ITemporaryFile : IAsyncDisposable
{
    /// <summary>Absolute path of the temporary file.</summary>
    string Path { get; }

    /// <summary>Opens the file for exclusive writing.</summary>
    Stream OpenWrite();
}
