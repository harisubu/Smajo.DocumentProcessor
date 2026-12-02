namespace Smajo.Epicor.POProcessor.Application.Abstractions;

/// <summary>
/// Permanent, write-once storage for document files (original PDFs, text-extraction artifacts). Files live outside
/// PostgreSQL; the database keeps their storage key, SHA-256 and size. API and Worker must share the same store.
/// </summary>
public interface IDocumentFileStore
{
    /// <summary>
    /// Creates a new file at <paramref name="storageKey"/> and lets <paramref name="write"/> fill it. Fails if the key
    /// already exists (files are never overwritten). If <paramref name="write"/> throws, the partial file is removed.
    /// The file is read-only afterwards.
    /// </summary>
    Task WriteNewAsync(string storageKey, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken);

    /// <summary>Opens a stored file for reading.</summary>
    /// <exception cref="FileNotFoundException">No file exists for the key.</exception>
    Task<Stream> OpenReadAsync(string storageKey, CancellationToken cancellationToken);

    /// <summary>
    /// Removes a file whose database record was never committed (compensation only; committed files are never deleted).
    /// </summary>
    Task DeleteUncommittedAsync(string storageKey, CancellationToken cancellationToken);
}
