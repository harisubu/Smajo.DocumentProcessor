using System.Runtime.InteropServices;

namespace Smajo.Epicor.POProcessor.Infrastructure.Native;

/// <summary>
/// Locates and loads native libraries from explicit local paths only. Nothing is ever downloaded; the Windows DLL
/// search path (current directory, PATH) is not used, so an unrelated DLL cannot be picked up by accident.
/// </summary>
internal static class NativeLibraryLocator
{
    /// <summary>Architecture folder name used by the native packages (x64, x86, arm64).</summary>
    public static string ArchitectureFolder => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        var other => other.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Candidate full paths for <paramref name="fileName"/>: the configured directory first (when set), otherwise the
    /// layouts produced by the build: <c>&lt;app&gt;\runtimes\win-&lt;arch&gt;\native</c>, <c>&lt;app&gt;\&lt;arch&gt;</c> and <c>&lt;app&gt;</c>.
    /// </summary>
    public static IReadOnlyList<string> Candidates(string fileName, string? configuredDirectory)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory))
        {
            return [Path.Combine(Path.GetFullPath(configuredDirectory), fileName)];
        }

        var baseDirectory = AppContext.BaseDirectory;
        return
        [
            Path.Combine(baseDirectory, "runtimes", $"win-{ArchitectureFolder}", "native", fileName),
            Path.Combine(baseDirectory, ArchitectureFolder, fileName),
            Path.Combine(baseDirectory, fileName),
        ];
    }

    /// <summary>The first candidate that exists on disk, or null.</summary>
    public static string? Find(string fileName, string? configuredDirectory) =>
        Candidates(fileName, configuredDirectory).FirstOrDefault(File.Exists);

    /// <summary>Loads the library from <paramref name="fullPath"/>; returns false instead of throwing.</summary>
    public static bool TryLoad(string fullPath, out nint handle) => NativeLibrary.TryLoad(fullPath, out handle);

    /// <summary>Resolves an export or throws <see cref="EntryPointNotFoundException"/>.</summary>
    public static nint Export(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out var address)
            ? address
            : throw new EntryPointNotFoundException($"Native export '{name}' was not found.");
}
