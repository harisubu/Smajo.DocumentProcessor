using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;

// Sanitized layout replica of a text-based PDF: every letter is redrawn (Helvetica) at its original baseline position,
// size and drawing order, one text object and one show operator per original text run, so PdfPig reports the same
// words and runs. Two kinds of replacement, both per letter, so word boundaries, gaps and line grouping are preserved:
//   * value rules: exact printed values (PO numbers, item identifiers, quantities, prices, amounts, dates) replaced by
//     synthetic values of the same format; matched on the word's visual (left-to-right) text, each exactly once;
//   * region rules: party data in configured regions replaced irreversibly (each letter by one representative of its
//     Helvetica width class, each digit by 0).
// See README.md. Usage: dotnet run --project tools/FixtureSanitizer -c Release -- <profile.json> <input.pdf> <output.pdf>
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
var profile = Profiles.Load(args[0]);

using var document = PdfDocument.Open(args[1]);
var pages = new List<(double Width, double Height, string Content)>();
var regionWords = 0;
var valueMatches = new int[profile.Values.Count];
foreach (var page in document.GetPages())
{
    if (page.Rotation.Value != 0)
    {
        throw new InvalidOperationException("Only unrotated pages are supported.");
    }

    var replacement = new Dictionary<Letter, string>(ReferenceEqualityComparer.Instance);
    foreach (var word in page.GetWords(NearestNeighbourWordExtractor.Instance))
    {
        if (string.IsNullOrWhiteSpace(word.Text))
        {
            continue;
        }

        var visual = word.Letters.OrderBy(letter => letter.StartBaseLine.X).ToList();
        var visualText = string.Concat(visual.Select(letter => letter.Value));
        var start = visual[0].StartBaseLine;

        var valueIndex = profile.Values.FindIndex(rule => rule.Matches(page.Number, start.Y, visualText));
        if (valueIndex >= 0)
        {
            var rule = profile.Values[valueIndex];
            if (rule.To.Length != visual.Count || visual.Any(letter => letter.Value.Length != 1))
            {
                throw new InvalidOperationException($"Value rule '{rule.From}' → '{rule.To}' does not fit the word's letters.");
            }

            valueMatches[valueIndex]++;
            for (var index = 0; index < visual.Count; index++)
            {
                replacement[visual[index]] = rule.To[index].ToString();
            }

            continue;
        }

        if (profile.Keep.Contains(word.Text))
        {
            continue;
        }

        var region = profile.Regions.FirstOrDefault(rule => rule.Matches(page.Number, start.X, start.Y));
        if (region is null)
        {
            continue;
        }

        regionWords++;
        foreach (var letter in word.Letters)
        {
            replacement[letter] = Substitution.Apply(letter.Value, region.Mode);
        }
    }

    var content = new StringBuilder();
    foreach (var run in page.Letters.GroupBy(letter => letter.TextSequence))
    {
        var letters = run.ToList();
        var first = letters[0];
        var size = first.PointSize;
        if (letters.Any(letter => Math.Abs(letter.PointSize - size) > 0.01 || Math.Abs(letter.StartBaseLine.Y - first.StartBaseLine.Y) > 0.01 || letter.RenderingMode != first.RenderingMode))
        {
            throw new InvalidOperationException("A run changes size, baseline or rendering mode.");
        }

        // Per-letter adjustments in the TJ array put every letter exactly at its original start position.
        var array = new StringBuilder();
        var pen = first.StartBaseLine.X;
        foreach (var letter in letters)
        {
            var value = replacement.GetValueOrDefault(letter, letter.Value);
            var adjustment = (pen - letter.StartBaseLine.X) * 1000 / size; // positive moves left
            if (Math.Abs(adjustment) > 0.0005)
            {
                array.Append(CultureInfo.InvariantCulture, $"{adjustment:0.###} ");
            }

            array.Append('<').Append(Encode(value)).Append("> ");
            pen = letter.StartBaseLine.X + Helvetica.Width(value) * size / 1000;
        }

        content.Append(CultureInfo.InvariantCulture,
            $"BT /F1 {size:0.###} Tf {(int)first.RenderingMode} Tr 1 0 0 1 {first.StartBaseLine.X:0.###} {first.StartBaseLine.Y:0.###} Tm [{array}] TJ ET\n");
    }

    pages.Add((page.Width, page.Height, content.ToString()));
}

var unmatched = profile.Values.Where((_, index) => valueMatches[index] != 1).ToList();
if (unmatched.Count > 0)
{
    throw new InvalidOperationException("Value rules must match exactly once: " + string.Join(", ", unmatched.Select(rule => $"'{rule.From}' (page {rule.Page}, y {rule.MinY}–{rule.MaxY})")));
}

File.WriteAllBytes(args[2], Writer.Build(pages));
Console.WriteLine($"{Path.GetFileName(args[2])}: {pages.Count} page(s), {profile.Values.Count} value(s) and {regionWords} party word(s) replaced");

static string Encode(string value)
{
    var hex = new StringBuilder();
    foreach (var character in value)
    {
        var code = character switch
        {
            'ł' => 0x81, // /Differences [129 /lslash]
            '±' => 0xB1,
            ' ' => 0xA0,
            >= ' ' and <= '~' => character,
            _ => throw new InvalidOperationException($"Character U+{(int)character:X4} is not supported in kept text."),
        };
        hex.Append(((int)code).ToString("X2", CultureInfo.InvariantCulture));
    }

    return hex.ToString();
}

enum Mode { All, Digits }

/// <summary>Party data: every word whose first letter starts in the region is replaced irreversibly.</summary>
sealed record Region(int Page, double MinX, double MaxX, double MinY, double MaxY, Mode Mode)
{
    public bool Matches(int page, double x, double y) => page == Page && x >= MinX && x <= MaxX && y >= MinY && y <= MaxY;
}

/// <summary>A printed value (visual text) on a page and baseline range, replaced by a synthetic value of equal length.</summary>
sealed record Value(int Page, double MinY, double MaxY, string From, string To)
{
    public bool Matches(int page, double y, string visualText) => page == Page && y >= MinY && y <= MaxY && visualText == From;
}

sealed record Profile(IReadOnlySet<string> Keep, IReadOnlyList<Region> Regions, List<Value> Values);

/// <summary>Helvetica advance widths (Adobe core-14 AFM, units of 1/1000 em).</summary>
static class Helvetica
{
    private const string Ascii =
        // space ! " # $ % & ' ( ) * + , - . / 0-9 : ; < = > ? @
        "278 278 355 556 556 889 667 191 333 333 389 584 278 333 278 278 556 556 556 556 556 556 556 556 556 556 278 278 584 584 584 556 1015 " +
        // A-Z
        "667 667 722 722 667 611 778 722 278 500 667 556 833 722 778 667 778 722 667 611 722 667 944 667 667 611 " +
        // [ \ ] ^ _ `
        "278 278 278 469 556 333 " +
        // a-z
        "556 556 500 556 556 278 556 556 222 222 500 222 833 556 556 556 556 333 500 278 556 500 722 500 500 500 " +
        // { | } ~
        "334 260 334 584";

    private static readonly int[] Widths = Ascii.Split(' ').Select(int.Parse).ToArray();

    public static double Width(string text) => text.Sum(character => character switch
    {
        >= ' ' and <= '~' => Widths[character - ' '],
        'ł' => 222,
        '±' => 584,
        ' ' => 278,
        _ => throw new InvalidOperationException($"No width for U+{(int)character:X4}."),
    });
}

/// <summary>
/// Loads a sanitizer profile (JSON): <c>keep</c> (words never replaced: form labels, countries, legal forms),
/// <c>regions</c> (party data, replaced irreversibly) and <c>values</c> (printed values and their synthetic
/// replacements). Profiles of real documents contain original values and are kept with the originals, never in the
/// repository.
/// </summary>
static class Profiles
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    public static Profile Load(string path)
    {
        var file = JsonSerializer.Deserialize<ProfileFile>(File.ReadAllText(path), Options)
            ?? throw new InvalidOperationException($"Profile '{path}' is empty.");
        return new Profile(file.Keep.ToHashSet(StringComparer.Ordinal), file.Regions, file.Values.ToList());
    }

    private sealed record ProfileFile(string? Comment, IReadOnlyList<string> Keep, IReadOnlyList<Region> Regions, IReadOnlyList<Value> Values);
}
/// <summary>
/// Irreversible replacement of party data: each letter becomes one representative of its Helvetica width class (case
/// kept), each digit becomes 0. Several letters map to the same representative, so the original cannot be recovered.
/// </summary>
static class Substitution
{
    // Exactly equal advance widths only: a narrower glyph would open a gap inside the word and split it. Letters whose
    // width is unique in their case (m, w, r, M, W, L, J, I) keep their glyph.
    private static readonly (string Letters, char Representative)[] Classes =
    [
        ("abdeghnopqu", 'n'), ("ckvxyzs", 'x'), ("ijl", 'l'), ("ft", 't'),
        ("ABEKPSVXY", 'X'), ("CDHNRU", 'H'), ("GOQ", 'O'), ("FTZ", 'T'),
    ];

    private static readonly Dictionary<char, char> Fold = new()
    {
        ['ą'] = 'a', ['ć'] = 'c', ['ę'] = 'e', ['ł'] = 'l', ['ń'] = 'n', ['ó'] = 'o', ['ś'] = 's', ['ź'] = 'z', ['ż'] = 'z',
        ['Ą'] = 'A', ['Ć'] = 'C', ['Ę'] = 'E', ['Ł'] = 'L', ['Ń'] = 'N', ['Ó'] = 'O', ['Ś'] = 'S', ['Ź'] = 'Z', ['Ż'] = 'Z',
    };

    public static string Apply(string value, Mode mode) => new(value.Select(character => Replace(character, mode)).ToArray());

    private static char Replace(char character, Mode mode)
    {
        if (char.IsAsciiDigit(character))
        {
            return '0';
        }

        if (mode == Mode.Digits)
        {
            return character;
        }

        var letter = Fold.GetValueOrDefault(character, character);
        foreach (var (letters, representative) in Classes)
        {
            if (letters.Contains(letter))
            {
                return representative;
            }
        }

        return letter; // "I" and punctuation keep their glyph
    }
}

static class Writer
{
    public static byte[] Build(IReadOnlyList<(double Width, double Height, string Content)> pages)
    {
        var objects = new List<string>();
        int Add(string body) { objects.Add(body); return objects.Count; }

        var font = Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding << /Type /Encoding /BaseEncoding /WinAnsiEncoding /Differences [129 /lslash] >> >>");
        var pagesId = objects.Count + 1 + pages.Count * 2;
        var pageIds = new List<int>();
        foreach (var (width, height, content) in pages)
        {
            var stream = Add($"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}endstream");
            pageIds.Add(Add(string.Create(CultureInfo.InvariantCulture,
                $"<< /Type /Page /Parent {pagesId} 0 R /MediaBox [0 0 {width:0.###} {height:0.###}] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R >>")));
        }

        Add($"<< /Type /Pages /Kids [{string.Join(' ', pageIds.Select(id => $"{id} 0 R"))}] /Count {pageIds.Count} >>");
        var catalog = Add($"<< /Type /Catalog /Pages {pagesId} 0 R >>");

        using var output = new MemoryStream();
        void Write(string text) { var bytes = Encoding.ASCII.GetBytes(text); output.Write(bytes); }
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(output.Position);
            Write($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xref = output.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write($"{offset:D10} 00000 n \n");
        }

        Write($"trailer\n<< /Size {objects.Count + 1} /Root {catalog} 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }
}
