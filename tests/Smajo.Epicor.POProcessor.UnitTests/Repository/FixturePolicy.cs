using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace Smajo.Epicor.POProcessor.UnitTests.Repository;

/// <summary>Kind of a <see cref="FixtureViolation"/>.</summary>
internal enum FixtureViolationKind
{
    /// <summary>A PDF (or fixture image) that is not in the allowlist.</summary>
    Unapproved,

    /// <summary>An allowlisted path whose content differs from the approved hash (replaced or edited).</summary>
    HashMismatch,

    /// <summary>An allowlist entry whose file does not exist (stale entry).</summary>
    MissingApprovedFile,

    /// <summary>A malformed allowlist entry.</summary>
    InvalidAllowlistEntry,

    /// <summary>Content that an approved fixture must not have: metadata, images, attachments, active content.</summary>
    UnsafeContent,

    /// <summary>A non-reserved e-mail address in a fixture's text.</summary>
    RealEmailAddress,

    /// <summary>A value from a local-only sanitizer profile found in the repository (local check only).</summary>
    OriginalValueFound,
}

/// <summary>One policy violation. Messages never contain document text or original values.</summary>
internal sealed record FixtureViolation(FixtureViolationKind Kind, string Path, string Detail)
{
    public override string ToString() => $"{Kind}: {Path}: {Detail}";
}

/// <summary>An approved fixture: path relative to the repository root (forward slashes) and its exact SHA-256.</summary>
internal sealed record ApprovedFixture(string Path, string Sha256, string Kind, string Source, string Approval);

/// <summary>The reviewable allowlist (<c>tests/FixtureAllowlist.json</c>).</summary>
internal sealed record FixtureAllowlist(IReadOnlyList<ApprovedFixture> Fixtures)
{
    public const string RelativePath = "tests/FixtureAllowlist.json";

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static FixtureAllowlist Empty { get; } = new([]);

    public static FixtureAllowlist Load(string path)
    {
        var file = JsonSerializer.Deserialize<File>(System.IO.File.ReadAllText(path), Options)
            ?? throw new InvalidOperationException($"'{path}' is empty.");
        return new FixtureAllowlist(file.Fixtures ?? []);
    }

    private sealed record File(string? Comment, IReadOnlyList<ApprovedFixture>? Fixtures);
}

/// <summary>
/// Phase 7a fixture protection: only explicitly approved, content-hashed test documents may exist in the repository.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>Detection by content</b>, not file name: every file named <c>*.pdf</c>, every other file whose first 1024
/// bytes contain <c>%PDF-</c> (source and documentation files excepted, since they may quote the signature) anywhere in
/// the working tree, plus PNG/JPEG/TIFF images under any <c>Fixtures</c> directory.
/// Build output (<c>bin</c>, <c>obj</c>, <c>TestResults</c>), <c>.git</c> and <c>.vs</c> are not scanned; everything else is,
/// including ignored folders, so originals must live outside the working tree.</item>
/// <item><b>Approval by hash</b>: the path must be allowlisted and the file's SHA-256 must equal the approved hash,
/// so renaming, replacing or editing a fixture needs a reviewed allowlist change.</item>
/// <item><b>Content rules</b> for approved PDFs: no document information other than Producer and dates, no XMP
/// metadata, no images, annotations or attachments, no active content (JavaScript, actions, URIs, forms), no
/// encryption and no object streams (which would hide objects from the raw scan); text e-mail addresses only on
/// reserved domains (<c>example.com/.net/.org</c>, <c>.example</c>, <c>.invalid</c>, <c>.test</c>).</item>
/// </list>
/// Customer names or values are never part of the policy: the local-only <see cref="FindOriginalValues"/> check reads
/// them from the sanitizer profiles outside Git and never reports them.
/// </remarks>
internal static partial class FixturePolicy
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "TestResults", "node_modules",
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".md", ".json", ".csproj", ".props", ".targets", ".sln", ".slnx", ".yml", ".yaml", ".txt", ".xml",
        ".http", ".ps1", ".sh", ".config", ".editorconfig", ".gitignore", ".gitattributes",
    };

    private static readonly string[] AllowedInformation = ["Producer", "CreationDate", "ModDate"];

    /// <summary>Checks <paramref name="root"/> against <paramref name="allowlist"/>.</summary>
    public static IReadOnlyList<FixtureViolation> Check(string root, FixtureAllowlist allowlist)
    {
        var violations = new List<FixtureViolation>();
        var approved = new Dictionary<string, ApprovedFixture>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in allowlist.Fixtures)
        {
            if (Validate(entry) is { } problem)
            {
                violations.Add(new FixtureViolation(FixtureViolationKind.InvalidAllowlistEntry, entry.Path ?? "<null>", problem));
            }
            else if (!approved.TryAdd(Normalize(entry.Path!), entry)) // Validate rejected a null path
            {
                violations.Add(new FixtureViolation(FixtureViolationKind.InvalidAllowlistEntry, entry.Path!, "Listed more than once."));
            }
        }

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Files(root))
        {
            if (!IsProtectedDocument(file))
            {
                continue;
            }

            var relative = Normalize(Path.GetRelativePath(root, file));
            found.Add(relative);
            if (!approved.TryGetValue(relative, out var entry))
            {
                violations.Add(new FixtureViolation(FixtureViolationKind.Unapproved, relative,
                    "Not in the fixture allowlist. Only approved synthetic or sanitized documents may be added (tests/README.md)."));
                continue;
            }

            var bytes = File.ReadAllBytes(file);
            if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(new FixtureViolation(FixtureViolationKind.HashMismatch, relative,
                    "Content differs from the approved SHA-256: the fixture was replaced or changed and must be re-approved."));
                continue;
            }

            if (IsPdf(bytes))
            {
                violations.AddRange(InspectPdf(relative, bytes));
            }
        }

        violations.AddRange(approved.Keys.Where(path => !found.Contains(path)).Select(path =>
            new FixtureViolation(FixtureViolationKind.MissingApprovedFile, path, "Allowlisted but not present; remove the stale entry.")));
        return violations;
    }

    /// <summary>The content rules for one approved PDF (see the class remarks).</summary>
    public static IReadOnlyList<FixtureViolation> InspectPdf(string path, byte[] bytes)
    {
        var violations = new List<FixtureViolation>();
        void Unsafe(string detail) => violations.Add(new FixtureViolation(FixtureViolationKind.UnsafeContent, path, detail));

        var raw = Encoding.Latin1.GetString(bytes);
        foreach (var key in ActiveContentKey().Matches(raw).Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal))
        {
            Unsafe($"Contains /{key}.");
        }

        if (violations.Count > 0)
        {
            return violations; // encrypted or object streams: the document is not inspected further
        }

        using var document = PdfDocument.Open(bytes);
        var information = document.Information.DocumentInformationDictionary;
        foreach (var key in (information?.Data.Keys ?? Enumerable.Empty<string>()).Where(key => !AllowedInformation.Contains(key, StringComparer.Ordinal)))
        {
            Unsafe($"Document information '{key}' is set (only Producer and dates are allowed).");
        }

        if (document.TryGetXmpMetadata(out _))
        {
            Unsafe("Contains XMP metadata.");
        }

        if (document.Advanced.TryGetEmbeddedFiles(out var attachments) && attachments is { Count: > 0 })
        {
            Unsafe("Contains embedded files.");
        }

        var text = new StringBuilder();
        foreach (var page in document.GetPages())
        {
            if (page.GetImages().Any())
            {
                Unsafe($"Page {page.Number} contains images (fixtures must be text-only; a scan could carry an original).");
            }

            if (page.GetAnnotations().Any())
            {
                Unsafe($"Page {page.Number} contains annotations.");
            }

            text.AppendJoin(' ', page.GetWords().Select(word => word.Text)).Append('\n');
        }

        var emails = EmailAddress().Matches(text.ToString()).Count(match => !IsReservedDomain(match.Groups[1].Value));
        if (emails > 0)
        {
            violations.Add(new FixtureViolation(FixtureViolationKind.RealEmailAddress, path,
                $"{emails} e-mail address(es) outside the reserved example domains."));
        }

        return violations;
    }

    /// <summary>
    /// Local-only check: values from sanitizer profiles (original document values, kept outside Git) that occur in the
    /// fixtures' text or in repository text files. <paramref name="sensitiveValues"/> are never reported, only where
    /// they come from (<c>source</c>) and where they occur.
    /// </summary>
    public static IReadOnlyList<FixtureViolation> FindOriginalValues(string root, IReadOnlyList<(string Value, string Source)> sensitiveValues)
    {
        var violations = new List<FixtureViolation>();
        if (sensitiveValues.Count == 0)
        {
            return violations;
        }

        foreach (var file in Files(root))
        {
            string? content = null;
            if (TextExtensions.Contains(Path.GetExtension(file)) || Path.GetFileName(file).StartsWith('.'))
            {
                content = File.ReadAllText(file);
            }
            else if (IsProtectedDocument(file) && IsPdf(File.ReadAllBytes(file)))
            {
                using var document = PdfDocument.Open(file);
                content = string.Join('\n', document.GetPages().Select(page => string.Join(' ', page.GetWords().Select(word => word.Text))));
            }

            if (content is null)
            {
                continue;
            }

            var relative = Normalize(Path.GetRelativePath(root, file));
            foreach (var group in sensitiveValues.Where(item => ContainsWord(content, item.Value)).GroupBy(item => item.Source))
            {
                violations.Add(new FixtureViolation(FixtureViolationKind.OriginalValueFound, relative,
                    $"{group.Count()} original value(s) from {group.Key} occur here."));
            }
        }

        return violations;
    }

    /// <summary>True for a file that the policy protects: a PDF by content or name, or an image under a Fixtures directory.</summary>
    public static bool IsProtectedDocument(string file)
    {
        if (Path.GetExtension(file).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (TextExtensions.Contains(Path.GetExtension(file)))
        {
            return false; // source and documentation may mention the "%PDF-" signature (the upload validator does)
        }

        Span<byte> head = stackalloc byte[1024];
        int read;
        using (var stream = File.OpenRead(file))
        {
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }

        head = head[..read];
        if (head.IndexOf("%PDF-"u8) >= 0)
        {
            return true;
        }

        var inFixtures = Path.GetDirectoryName(file)!.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(segment => segment.Equals("Fixtures", StringComparison.OrdinalIgnoreCase));
        return inFixtures && (head.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 }) // PNG
            || head.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })                 // JPEG
            || head.StartsWith("II*\0"u8) || head.StartsWith("MM\0*"u8));        // TIFF
    }

    /// <summary>All files below <paramref name="root"/> except build output and VCS directories.</summary>
    public static IEnumerable<string> Files(string root)
    {
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                yield return file;
            }

            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if (!SkippedDirectories.Contains(Path.GetFileName(child)))
                {
                    pending.Push(child);
                }
            }
        }
    }

    private static string? Validate(ApprovedFixture entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Path) || Path.IsPathRooted(entry.Path) || entry.Path.Contains("..", StringComparison.Ordinal))
        {
            return "Path must be relative to the repository root.";
        }

        if (entry.Sha256 is null || !Sha256Pattern().IsMatch(entry.Sha256))
        {
            return "sha256 must be 64 hexadecimal characters.";
        }

        if (entry.Kind is not ("Synthetic" or "Sanitized"))
        {
            return "kind must be 'Synthetic' or 'Sanitized'.";
        }

        return string.IsNullOrWhiteSpace(entry.Source) || string.IsNullOrWhiteSpace(entry.Approval)
            ? "source and approval must say how the fixture was made and who or which decision approved it."
            : null;
    }

    private static bool IsPdf(ReadOnlySpan<byte> bytes) => bytes[..Math.Min(bytes.Length, 1024)].IndexOf("%PDF-"u8) >= 0;

    private static string Normalize(string path) => path.Replace('\\', '/');

    private static bool IsReservedDomain(string domain)
    {
        var name = domain.ToLowerInvariant();
        return name is "example.com" or "example.net" or "example.org"
            || name.EndsWith(".example.com", StringComparison.Ordinal)
            || name.EndsWith(".example", StringComparison.Ordinal)
            || name.EndsWith(".invalid", StringComparison.Ordinal)
            || name.EndsWith(".test", StringComparison.Ordinal);
    }

    /// <summary>Whole-word, case-sensitive occurrence (so "Main" does not match "Maintenance").</summary>
    private static bool ContainsWord(string content, string value)
    {
        for (var index = content.IndexOf(value, StringComparison.Ordinal); index >= 0; index = content.IndexOf(value, index + 1, StringComparison.Ordinal))
        {
            var before = index == 0 || !char.IsLetterOrDigit(content[index - 1]);
            var end = index + value.Length;
            var after = end == content.Length || !char.IsLetterOrDigit(content[end]);
            if (before && after)
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"/(JavaScript|JS|OpenAction|AA|Launch|EmbeddedFiles?|URI|SubmitForm|ImportData|RichMedia|XFA|AcroForm|Encrypt|ObjStm)(?![A-Za-z0-9])")]
    private static partial Regex ActiveContentKey();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@([A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+)")]
    private static partial Regex EmailAddress();

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Pattern();
}
