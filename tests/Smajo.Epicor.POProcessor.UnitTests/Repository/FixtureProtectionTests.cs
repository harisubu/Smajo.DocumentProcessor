using System.Security.Cryptography;
using System.Text;
using Smajo.Epicor.POProcessor.TestSupport;
using UglyToad.PdfPig.Writer;

namespace Smajo.Epicor.POProcessor.UnitTests.Repository;

/// <summary>
/// Phase 7a fixture protection: the repository contains only allowlisted, content-hashed synthetic or sanitized test
/// documents. The mechanism tests use synthetic PDFs in a temporary directory only.
/// </summary>
public sealed class FixtureProtectionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("poprocessor-fixture-policy-").FullName;

    // The repository itself

    [Fact]
    public void Repository_ContainsOnlyApprovedFixtures()
    {
        var root = RepositoryRoot();

        var violations = FixturePolicy.Check(root, FixtureAllowlist.Load(Path.Combine(root, FixtureAllowlist.RelativePath)));

        Assert.True(violations.Count == 0, "Fixture policy violations:\n" + string.Join('\n', violations));
    }

    [Fact]
    public void Allowlist_ListsEveryCommittedFixture_WithKindSourceAndApproval()
    {
        var root = RepositoryRoot();
        var allowlist = FixtureAllowlist.Load(Path.Combine(root, FixtureAllowlist.RelativePath));

        Assert.NotEmpty(allowlist.Fixtures);
        Assert.All(allowlist.Fixtures, entry =>
        {
            Assert.Contains(entry.Kind, new[] { "Synthetic", "Sanitized" });
            Assert.False(string.IsNullOrWhiteSpace(entry.Source));
            Assert.False(string.IsNullOrWhiteSpace(entry.Approval));
        });
    }

    [Fact]
    public void LocalProfiles_NoOriginalValueOccursInTheRepository()
    {
        var profiles = LocalSanitizerProfiles.RequireDirectory();
        var root = RepositoryRoot();
        var generic = LocalSanitizerProfiles.GenericWords(root);
        var values = LocalSanitizerProfiles.SensitiveValues(profiles, LocalOriginals.Directory)
            .Where(item => !generic.Contains(item.Value))
            .ToList();
        Assert.NotEmpty(values);

        var violations = FixturePolicy.FindOriginalValues(root, values);

        // Messages name the profile and the file, never the value.
        Assert.True(violations.Count == 0, "Original values found:\n" + string.Join('\n', violations));
    }

    // The mechanism, on synthetic PDFs

    [Fact]
    public void UnapprovedPdf_IsRejected()
    {
        Write("tests/Fixtures/New.pdf", SyntheticPdf());

        var violation = Assert.Single(FixturePolicy.Check(_root, FixtureAllowlist.Empty));

        Assert.Equal(FixtureViolationKind.Unapproved, violation.Kind);
        Assert.Equal("tests/Fixtures/New.pdf", violation.Path);
    }

    [Fact]
    public void ApprovedSyntheticPdf_IsAccepted()
    {
        var bytes = SyntheticPdf();
        Write("tests/Fixtures/Synthetic.pdf", bytes);

        Assert.Empty(FixturePolicy.Check(_root, Approve(("tests/Fixtures/Synthetic.pdf", bytes))));
    }

    [Fact]
    public void ApprovedPath_WithReplacedContent_IsRejected()
    {
        // A file name alone gives no confidence: the approval is bound to the content hash.
        var approved = SyntheticPdf("Approved text");
        Write("tests/Fixtures/Synthetic.pdf", SyntheticPdf("Replaced text"));

        var violation = Assert.Single(FixturePolicy.Check(_root, Approve(("tests/Fixtures/Synthetic.pdf", approved))));

        Assert.Equal(FixtureViolationKind.HashMismatch, violation.Kind);
    }

    [Theory]
    [InlineData("tests/Fixtures/scan.bin")]
    [InlineData("docs/attachment")]
    [InlineData("src/Some.Project/Resources/form.dat")]
    public void PdfUnderAnotherNameOrDirectory_IsDetectedByContent(string path)
    {
        Write(path, SyntheticPdf());

        Assert.Equal(FixtureViolationKind.Unapproved, Assert.Single(FixturePolicy.Check(_root, FixtureAllowlist.Empty)).Kind);
    }

    [Fact]
    public void SourceFileQuotingThePdfSignature_IsNotADocument()
    {
        Write("src/Validator.cs", Encoding.ASCII.GetBytes("private static readonly byte[] Signature = \"%PDF-\"u8.ToArray();"));

        Assert.Empty(FixturePolicy.Check(_root, FixtureAllowlist.Empty));
    }

    [Fact]
    public void ScanImageInAFixturesDirectory_IsDetected_ButOtherImagesAreNot()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0];
        Write("tests/Fixtures/page1.png", png);
        Write("docs/images/diagram.png", png);

        var violation = Assert.Single(FixturePolicy.Check(_root, FixtureAllowlist.Empty));

        Assert.Equal("tests/Fixtures/page1.png", violation.Path);
    }

    [Fact]
    public void BuildOutputAndGitDirectories_AreNotScanned()
    {
        Write("tests/Project/bin/Release/Fixtures/Copy.pdf", SyntheticPdf());
        Write("tests/Project/obj/Copy.pdf", SyntheticPdf());
        Write(".git/objects/blob.pdf", SyntheticPdf());

        Assert.Empty(FixturePolicy.Check(_root, FixtureAllowlist.Empty));
    }

    [Fact]
    public void StaleAndMalformedAllowlistEntries_AreReported()
    {
        var allowlist = new FixtureAllowlist(
        [
            new ApprovedFixture("tests/Fixtures/Gone.pdf", new string('a', 64), "Synthetic", "generator", "review"),
            new ApprovedFixture("tests/Fixtures/Bad.pdf", "not-a-hash", "Synthetic", "generator", "review"),
            new ApprovedFixture("tests/Fixtures/Original.pdf", new string('b', 64), "Original", "customer", "review"),
            new ApprovedFixture("tests/Fixtures/Unexplained.pdf", new string('c', 64), "Sanitized", "", ""),
        ]);

        var kinds = FixturePolicy.Check(_root, allowlist).Select(violation => (violation.Kind, violation.Path)).ToList();

        Assert.Contains((FixtureViolationKind.MissingApprovedFile, "tests/Fixtures/Gone.pdf"), kinds);
        Assert.Contains((FixtureViolationKind.InvalidAllowlistEntry, "tests/Fixtures/Bad.pdf"), kinds);
        Assert.Contains((FixtureViolationKind.InvalidAllowlistEntry, "tests/Fixtures/Original.pdf"), kinds);
        Assert.Contains((FixtureViolationKind.InvalidAllowlistEntry, "tests/Fixtures/Unexplained.pdf"), kinds);
    }

    // Content rules for approved PDFs

    [Fact]
    public void ApprovedPdf_WithAuthorOrTitleMetadata_IsRejected()
    {
        var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Author = "Synthetic Author";
        builder.DocumentInformation.Title = "Synthetic Title";
        var page = builder.AddPage(595, 842);
        page.AddText("Synthetic", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica));
        var bytes = builder.Build();

        var details = FixturePolicy.InspectPdf("x.pdf", bytes).Select(violation => violation.Detail).ToList();

        Assert.Contains(details, detail => detail.Contains("'Author'", StringComparison.Ordinal));
        Assert.Contains(details, detail => detail.Contains("'Title'", StringComparison.Ordinal));
    }

    [Fact]
    public void ApprovedPdf_WithAnImage_IsRejected()
    {
        var builder = new RawPdfBuilder();
        builder.AddPage().Text("Synthetic", 50, 700).Image(50, 400, 100, 100);

        var violation = Assert.Single(FixturePolicy.InspectPdf("x.pdf", builder.Build()));

        Assert.Equal(FixtureViolationKind.UnsafeContent, violation.Kind);
        Assert.Contains("images", violation.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/OpenAction << /S /JavaScript /JS (app.alert(1)) >>")]
    [InlineData("/Encrypt 9 0 R")]
    [InlineData("/Type /ObjStm")]
    public void ApprovedPdf_WithActiveContentEncryptionOrObjectStreams_IsRejected(string fragment)
    {
        var bytes = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(SyntheticPdf()) + $"\n% appended\n{fragment}\n");

        Assert.All(FixturePolicy.InspectPdf("x.pdf", bytes), violation => Assert.Equal(FixtureViolationKind.UnsafeContent, violation.Kind));
        Assert.NotEmpty(FixturePolicy.InspectPdf("x.pdf", bytes));
    }

    [Fact]
    public void EmailAddresses_OnlyReservedDomainsAreAccepted()
    {
        Assert.Empty(FixturePolicy.InspectPdf("x.pdf", SyntheticPdf("orders@example.invalid sales@example.com")));

        var violation = Assert.Single(FixturePolicy.InspectPdf("x.pdf", SyntheticPdf("buyer@realcompany.co")));
        Assert.Equal(FixtureViolationKind.RealEmailAddress, violation.Kind);
        Assert.DoesNotContain("realcompany", violation.Detail, StringComparison.Ordinal); // never echoes the address
    }

    [Fact]
    public void CommittedFixtures_SatisfyTheContentRules()
    {
        var fixtures = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.pdf");

        Assert.NotEmpty(fixtures);
        Assert.All(fixtures, file => Assert.Empty(FixturePolicy.InspectPdf(Path.GetFileName(file), File.ReadAllBytes(file))));
    }

    // Original-value scan mechanism (synthetic profile values)

    [Fact]
    public void OriginalValueScan_ReportsTheFileAndSource_ButNeverTheValue()
    {
        Write("docs/Notes.md", Encoding.UTF8.GetBytes("Shipped by Zyxwvut Holdings to the warehouse."));
        Write("tests/Fixtures/Clean.pdf", SyntheticPdf("Hubco Vial"));
        Write("tests/Fixtures/Leaky.pdf", SyntheticPdf("Zyxwvut Holdings"));
        Write("src/Code.cs", Encoding.UTF8.GetBytes("var maintenance = \"Zyxwvutness\";")); // not a whole word

        var violations = FixturePolicy.FindOriginalValues(_root, [("Zyxwvut", "sample.json (party data)")]);

        Assert.Equal(["docs/Notes.md", "tests/Fixtures/Leaky.pdf"], violations.Select(violation => violation.Path).Order(StringComparer.Ordinal));
        Assert.All(violations, violation =>
        {
            Assert.Equal(FixtureViolationKind.OriginalValueFound, violation.Kind);
            Assert.Contains("sample.json", violation.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain("Zyxwvut", violation.ToString(), StringComparison.Ordinal);
        });
    }

    // Helpers

    private static byte[] SyntheticPdf(string text = "Synthetic fixture") =>
        TestPdfFactory.Create([new TestText(text, 50, 700)]);

    private static FixtureAllowlist Approve(params (string Path, byte[] Bytes)[] files) =>
        new(files.Select(file => new ApprovedFixture(file.Path, Convert.ToHexStringLower(SHA256.HashData(file.Bytes)), "Synthetic", "test generator", "unit test")).ToList());

    private void Write(string relative, byte[] bytes)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>The repository root: the directory holding the solution file above the test output.</summary>
    internal static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Smajo.Epicor.POProcessor.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (Smajo.Epicor.POProcessor.sln) not found above the test output.");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
