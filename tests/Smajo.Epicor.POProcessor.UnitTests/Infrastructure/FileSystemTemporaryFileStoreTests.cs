using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Infrastructure.Storage;
using Smajo.Epicor.POProcessor.UnitTests.TestSupport;

namespace Smajo.Epicor.POProcessor.UnitTests.Infrastructure;

public sealed class FileSystemTemporaryFileStoreTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateAsync_CreatesRandomlyNamedFileInConfiguredRoot()
    {
        var root = Path.Combine(_directory.Path, "nested");
        var store = CreateStore(root);

        await using var first = await store.CreateAsync(".pdf", CancellationToken);
        await using var second = await store.CreateAsync(".pdf", CancellationToken);

        Assert.True(File.Exists(first.Path));
        Assert.Equal(Path.GetFullPath(root), Path.GetDirectoryName(first.Path));
        Assert.EndsWith(".pdf", first.Path, StringComparison.Ordinal);
        Assert.NotEqual(first.Path, second.Path);
    }

    [Fact]
    public async Task DisposeAsync_DeletesFile()
    {
        var store = CreateStore(_directory.Path);
        var file = await store.CreateAsync(".pdf", CancellationToken);
        await using (var stream = file.OpenWrite())
        {
            await stream.WriteAsync("%PDF-"u8.ToArray(), CancellationToken);
        }

        await file.DisposeAsync();
        await file.DisposeAsync(); // idempotent

        Assert.False(File.Exists(file.Path));
        Assert.Empty(_directory.Files());
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData(".")]
    [InlineData("../x")]
    [InlineData(".p/f")]
    public async Task CreateAsync_UnsafeExtension_Throws(string extension)
    {
        var store = CreateStore(_directory.Path);

        await Assert.ThrowsAsync<ArgumentException>(() => store.CreateAsync(extension, CancellationToken));
    }

    public void Dispose() => _directory.Dispose();

    private static FileSystemTemporaryFileStore CreateStore(string root) =>
        new(Options.Create(new TemporaryStorageOptions { RootPath = root }), NullLogger<FileSystemTemporaryFileStore>.Instance);
}
