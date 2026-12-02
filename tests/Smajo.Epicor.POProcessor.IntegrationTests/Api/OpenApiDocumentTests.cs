using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>
/// Publishes the OpenAPI contract for the Angular repository (Phase 1E). <c>docs/openapi/v1.json</c> must equal the
/// document the API generates. After an intended API change, regenerate it with
/// <c>POPROCESSOR_UPDATE_OPENAPI=1 dotnet test --project tests/Smajo.Epicor.POProcessor.IntegrationTests --filter-class "*OpenApiDocumentTests"</c>.
/// </summary>
public sealed class OpenApiDocumentTests : IClassFixture<ApiFactory>
{
    public const string UpdateVariable = "POPROCESSOR_UPDATE_OPENAPI";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly ApiFactory _factory;

    public OpenApiDocumentTests(ApiFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PublishedDocument_MatchesGeneratedDocument()
    {
        using var client = _factory.CreateAnonymousClient();
        using var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var document = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
        document.Remove("servers"); // host of the test server, not part of the contract
        var generated = document.ToJsonString(Indented).ReplaceLineEndings("\n") + "\n";

        var path = Path.Combine(RepositoryRoot(), "docs", "openapi", "v1.json");
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, generated, TestContext.Current.CancellationToken);
        }

        Assert.True(File.Exists(path), $"{path} is missing; set {UpdateVariable}=1 to generate it.");
        var published = (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).ReplaceLineEndings("\n");
        Assert.True(published == generated, $"docs/openapi/v1.json is out of date; set {UpdateVariable}=1 and run this test to regenerate it.");
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (Directory.Build.props) not found.");
    }
}
