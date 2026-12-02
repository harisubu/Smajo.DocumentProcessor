namespace Smajo.Epicor.POProcessor.TestSupport;

/// <summary>
/// Locates unredacted real documents for local-only regression tests.
/// </summary>
/// <remarks>
/// Real customer documents are not stored in the repository; committed fixtures are sanitized replicas (see
/// <c>tools/FixtureSanitizer/README.md</c>). Set <c>POPROCESSOR_LOCAL_FIXTURES</c> to a directory containing the
/// originals (file names as received, for example <c>Purchase Order_380216.pdf</c>). Without it, or when a file is
/// missing, tests that need them are reported as skipped with a reason, never silently passed.
/// </remarks>
internal static class LocalFixtures
{
    public const string Variable = "POPROCESSOR_LOCAL_FIXTURES";

    /// <summary>The full path of the local original <paramref name="fileName"/>, or skips the current test.</summary>
    public static string Require(string fileName)
    {
        var directory = Environment.GetEnvironmentVariable(Variable);
        var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, fileName);
        if (path is null || !File.Exists(path))
        {
            Assert.Skip($"Local-only fixture test skipped: set {Variable} to a directory containing '{fileName}'.");
        }

        return path!;
    }
}
