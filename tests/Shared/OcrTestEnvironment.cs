namespace Smajo.Epicor.POProcessor.TestSupport;

/// <summary>
/// Locates local Tesseract language data for tests that run the real OCR engine.
/// </summary>
/// <remarks>
/// Language files are not stored in the repository. Set <c>POPROCESSOR_TEST_TESSDATA</c> to a directory containing
/// <c>eng.traineddata</c> (see README, "OCR tests"). Without it, tests that need the engine are reported as skipped
/// with the reason below, never silently passed.
/// </remarks>
internal static class OcrTestEnvironment
{
    public const string TessDataVariable = "POPROCESSOR_TEST_TESSDATA";

    public const string SkipReason =
        $"Real-OCR test skipped: set {TessDataVariable} to a directory containing eng.traineddata.";

    /// <summary>The configured language data directory, or null when it is not available.</summary>
    public static string? TessDataPath
    {
        get
        {
            var path = Environment.GetEnvironmentVariable(TessDataVariable);
            return !string.IsNullOrWhiteSpace(path) && File.Exists(Path.Combine(path, "eng.traineddata")) ? path : null;
        }
    }

    public static bool IsAvailable => TessDataPath is not null;

    /// <summary>Returns the language data directory or skips the current test.</summary>
    public static string RequireTessData() => TessDataPath ?? throw SkipException();

    private static Exception SkipException()
    {
        Assert.Skip(SkipReason);
        return new InvalidOperationException("Unreachable.");
    }
}
