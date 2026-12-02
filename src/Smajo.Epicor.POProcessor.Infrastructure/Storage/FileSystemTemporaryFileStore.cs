using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;

namespace Smajo.Epicor.POProcessor.Infrastructure.Storage;

/// <summary>
/// Creates temporary files with random names in a private local directory.
/// </summary>
/// <remarks>
/// File names are random GUIDs and never derived from client input. On Linux/macOS the directory and
/// files are created with owner-only permissions; on Windows they inherit the ACL of the configured directory.
/// </remarks>
public sealed partial class FileSystemTemporaryFileStore : ITemporaryFileStore
{
    private const int MaxExtensionLength = 10;

    private const UnixFileMode OwnerOnlyDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const UnixFileMode OwnerOnlyFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string _rootPath;
    private readonly ILogger<FileSystemTemporaryFileStore> _logger;

    public FileSystemTemporaryFileStore(IOptions<TemporaryStorageOptions> options, ILogger<FileSystemTemporaryFileStore> logger)
    {
        var configuredPath = options.Value.RootPath;
        _rootPath = string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(Path.GetTempPath(), TemporaryStorageOptions.DefaultDirectoryName)
            : Path.GetFullPath(configuredPath);
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<ITemporaryFile> CreateAsync(string extension, CancellationToken cancellationToken)
    {
        ValidateExtension(extension);
        cancellationToken.ThrowIfCancellationRequested();

        EnsureRootDirectory();

        var path = Path.Combine(_rootPath, $"{Guid.NewGuid():N}{extension}");

        // CreateNew guarantees we never reuse or overwrite an existing file.
        var createOptions = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };

        if (!OperatingSystem.IsWindows())
        {
            createOptions.UnixCreateMode = OwnerOnlyFileMode;
        }

        using (new FileStream(path, createOptions))
        {
        }

        return Task.FromResult<ITemporaryFile>(new TemporaryFile(path, this));
    }

    private void EnsureRootDirectory()
    {
        if (Directory.Exists(_rootPath))
        {
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_rootPath);
        }
        else
        {
            Directory.CreateDirectory(_rootPath, OwnerOnlyDirectoryMode);
        }
    }

    private static void ValidateExtension(string extension)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);

        var isValid = extension.Length <= MaxExtensionLength
            && extension[0] == '.'
            && extension.Skip(1).All(char.IsAsciiLetterOrDigit)
            && extension.Length > 1;

        if (!isValid)
        {
            throw new ArgumentException("The extension must be a dot followed by ASCII letters or digits.", nameof(extension));
        }
    }

    private void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogDeleteFailed(exception.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A temporary file could not be deleted ({ExceptionType})")]
    private partial void LogDeleteFailed(string exceptionType);

    private sealed class TemporaryFile : ITemporaryFile
    {
        private const int WriteBufferSizeBytes = 81_920;

        private readonly FileSystemTemporaryFileStore _owner;
        private int _disposed;

        public TemporaryFile(string path, FileSystemTemporaryFileStore owner)
        {
            Path = path;
            _owner = owner;
        }

        public string Path { get; }

        public Stream OpenWrite() =>
            new FileStream(Path, FileMode.Open, FileAccess.Write, FileShare.None, WriteBufferSizeBytes, FileOptions.Asynchronous);

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Delete(Path);
            }

            return ValueTask.CompletedTask;
        }
    }
}
