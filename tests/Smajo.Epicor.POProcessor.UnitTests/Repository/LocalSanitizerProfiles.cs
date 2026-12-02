using System.Text.Json;
using System.Text.RegularExpressions;
using Smajo.Epicor.POProcessor.TestSupport;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

namespace Smajo.Epicor.POProcessor.UnitTests.Repository;

/// <summary>
/// Reads the local-only FixtureSanitizer profiles (outside Git) to obtain the <b>original</b> values they replace, for the
/// local repository scan in <see cref="FixturePolicy.FindOriginalValues"/>. The values stay in memory and are never
/// written or reported.
/// </summary>
/// <remarks>
/// <c>POPROCESSOR_FIXTURE_PROFILES</c> names the profile directory. A profile contributes its value rules
/// (<c>values[].from</c>) and, when the original named in its <c>comment</c> is in <c>POPROCESSOR_LOCAL_FIXTURES</c>,
/// the party words the sanitizer replaces (words starting in a region, except <c>keep</c>). Only distinctive values
/// are used, so ordinary words and short numbers do not produce false alarms: at least 4 letters or at least 6 digits,
/// and not a <see cref="GenericWords"/> word.
/// </remarks>
internal static partial class LocalSanitizerProfiles
{
    public const string Variable = "POPROCESSOR_FIXTURE_PROFILES";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The profile directory, or skips the current test.</summary>
    public static string RequireDirectory()
    {
        var directory = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory) || Directory.GetFiles(directory, "*.json").Length == 0)
        {
            Assert.Skip($"Local-only check skipped: set {Variable} to the directory with the FixtureSanitizer profiles.");
        }

        return directory!;
    }

    /// <summary>Distinctive original values with their source (profile file name and rule kind, never the value).</summary>
    public static IReadOnlyList<(string Value, string Source)> SensitiveValues(string profileDirectory, string? originalsDirectory)
    {
        var values = new List<(string, string)>();
        foreach (var path in Directory.GetFiles(profileDirectory, "*.json").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            var profile = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), Options);
            if (profile is null)
            {
                continue;
            }

            values.AddRange((profile.Values ?? []).Select(rule => rule.From).Where(IsDistinctive).Select(value => (value!, $"{name} (value rules)")));

            var original = profile.Comment is { } comment && OriginalName().Match(comment) is { Success: true } match ? match.Groups[1].Value : null;
            var originalPath = original is null || string.IsNullOrWhiteSpace(originalsDirectory) ? null : Path.Combine(originalsDirectory, original);
            if (originalPath is null || !File.Exists(originalPath))
            {
                continue;
            }

            var keep = new HashSet<string>(profile.Keep ?? [], StringComparer.Ordinal);
            using var document = PdfDocument.Open(originalPath);
            foreach (var page in document.GetPages())
            {
                foreach (var word in page.GetWords(NearestNeighbourWordExtractor.Instance))
                {
                    var start = word.Letters.OrderBy(letter => letter.StartBaseLine.X).First().StartBaseLine;
                    var inRegion = (profile.Regions ?? []).Any(region => region.Page == page.Number
                        && start.X >= region.MinX && start.X <= region.MaxX && start.Y >= region.MinY && start.Y <= region.MaxY);
                    var text = Trim(word.Text);
                    if (inRegion && !keep.Contains(word.Text) && IsDistinctive(text))
                    {
                        values.Add((text, $"{name} (party data)"));
                    }
                }
            }
        }

        return values.Distinct().ToList();
    }

    /// <summary>
    /// Words that are provably not customer data: the repository's own product name (the solution file name, for
    /// example "Smajo", "Epicor") and every word of the third-party licence notices (ordinary English and legal words
    /// such as "Software" or "Street"). A party word in this set is not looked for.
    /// </summary>
    public static IReadOnlySet<string> GenericWords(string repositoryRoot)
    {
        var words = new HashSet<string>(CommonAddressWords, StringComparer.OrdinalIgnoreCase);
        foreach (var solution in System.IO.Directory.GetFiles(repositoryRoot, "*.sln"))
        {
            words.UnionWith(Path.GetFileNameWithoutExtension(solution).Split('.'));
        }

        var notices = Path.Combine(repositoryRoot, "third-party-notices");
        if (System.IO.Directory.Exists(notices))
        {
            foreach (var file in System.IO.Directory.EnumerateFiles(notices, "*", SearchOption.AllDirectories))
            {
                words.UnionWith(WordPattern().Matches(File.ReadAllText(file)).Select(match => match.Value));
            }
        }

        return words;
    }

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'.-]*[\p{L}\p{N}]|[\p{L}\p{N}]")]
    private static partial Regex WordPattern();

    /// <summary>
    /// Distinctive enough to identify a document: at least 4 letters (a name, a place, a description word) or at least
    /// 6 digits (an identifier, a phone number, a precise price or a date). Short quantities such as "12.00EA" are not.
    /// </summary>
    private static bool IsDistinctive(string? value) =>
        !string.IsNullOrWhiteSpace(value) && (value.Count(char.IsLetter) >= 4 || value.Count(char.IsDigit) >= 6);

    /// <summary>Generic address and form words (not customer data) that party regions also contain.</summary>
    private static readonly string[] CommonAddressWords =
    [
        "Main", "Street", "Road", "Avenue", "Lane", "Drive", "Way", "Park", "Block", "Floor", "Building", "Suite", "Unit",
        "Cover", "Office", "House", "Centre", "Center", "Industrial", "Estate", "North", "South", "East", "West",
        "Phone", "Email", "Contact", "Attention", "Purchasing", "Department", "Sales", "Address", "Country",
    ];

    private static string Trim(string word) => word.Trim('.', ',', ';', ':', '(', ')', '"', '\'');

    /// <summary>The original's file name, quoted in the profile comment (for example "... for 'Name.pdf'.").</summary>
    [GeneratedRegex(@"'([^']+\.pdf)'", RegexOptions.IgnoreCase)]
    private static partial Regex OriginalName();

    private sealed record Profile(string? Comment, IReadOnlyList<string>? Keep, IReadOnlyList<Region>? Regions, IReadOnlyList<ValueRule>? Values);

    private sealed record Region(int Page, double MinX, double MaxX, double MinY, double MaxY);

    private sealed record ValueRule(string? From);
}

/// <summary>Reads <c>POPROCESSOR_LOCAL_FIXTURES</c> without skipping (the originals are optional for the profile scan).</summary>
internal static class LocalOriginals
{
    public static string? Directory => Environment.GetEnvironmentVariable(LocalFixtures.Variable);
}
