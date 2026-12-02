namespace Smajo.Epicor.POProcessor.UnitTests.TestSupport;

/// <summary>A unique scratch directory per test, removed on dispose.</summary>
internal sealed class TemporaryDirectory : IDisposable
{
    public TemporaryDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Smajo.Epicor.POProcessor.UnitTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string WriteFile(string fileName, byte[] content)
    {
        var filePath = System.IO.Path.Combine(Path, fileName);
        File.WriteAllBytes(filePath, content);
        return filePath;
    }

    public string[] Files() => Directory.GetFiles(Path);

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
