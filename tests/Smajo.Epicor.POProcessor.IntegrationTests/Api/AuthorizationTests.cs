using System.Net;
using System.Text.Json;
using Smajo.Epicor.POProcessor.Domain.Identity;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;
using Smajo.Epicor.POProcessor.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Api;

/// <summary>Backend-enforced authentication and role-based authorisation (Phase 1C). No database needed.</summary>
public sealed class AuthorizationTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public AuthorizationTests(ApiFactory factory)
    {
        _factory = factory;
    }

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/api/documents/extract-text")]
    [InlineData("/api/documents/extract-purchase-order")]
    public async Task ExtractionEndpoints_WithoutToken_Return401(string route)
    {
        using var client = _factory.CreateAnonymousClient();

        using var response = await client.PostAsync(route, PdfContent(), CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task ExtractionEndpoint_ForViewer_Returns403()
    {
        using var client = _factory.CreateClientWithRoles(Roles.Viewer);

        using var response = await client.PostAsync("/api/documents/extract-text", PdfContent(), CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(Roles.Approver)]
    [InlineData(Roles.Administrator)]
    public async Task ExtractionEndpoint_ForReviewers_Succeeds(string role)
    {
        using var client = _factory.CreateClientWithRoles(role);

        using var response = await client.PostAsync("/api/documents/extract-text", PdfContent(), CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(Roles.Viewer)]
    [InlineData(Roles.Approver)]
    public async Task UserAdministration_ForNonAdministrators_Returns403(string role)
    {
        using var client = _factory.CreateClientWithRoles(role);

        using var response = await client.GetAsync("/api/users", CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Roles_ForAdministrator_ListsTheRoleMatrix()
    {
        using var client = _factory.CreateClientWithRoles(Roles.Administrator);

        using var document = JsonDocument.Parse(await client.GetStringAsync("/api/roles", CancellationToken));
        var roles = document.RootElement.EnumerateArray().ToDictionary(
            role => role.GetProperty("name").GetString()!,
            role => role.GetProperty("permissions").EnumerateArray().Select(permission => permission.GetString()).ToList());

        Assert.Equal([Roles.Administrator, Roles.Approver, Roles.Viewer], roles.Keys);
        Assert.Contains("users.manage", roles[Roles.Administrator]);
        Assert.Contains("documents.approve", roles[Roles.Approver]);
        Assert.DoesNotContain("users.manage", roles[Roles.Approver]);
        Assert.Equal(["audit.read", "dashboard.read", "documents.read", "integration.read"], roles[Roles.Viewer]);
    }

    [Fact]
    public async Task ExpiredOrForeignTokens_AreRejected()
    {
        using var expired = _factory.CreateAnonymousClient();
        expired.DefaultRequestHeaders.Authorization = new("Bearer", TestTokens.Create(Guid.NewGuid(), [Roles.Administrator], DateTime.UtcNow.AddMinutes(-5)));
        using var foreign = _factory.CreateAnonymousClient();
        foreign.DefaultRequestHeaders.Authorization = new(
            "Bearer", TestTokens.Create(Guid.NewGuid(), [Roles.Administrator], DateTime.UtcNow.AddMinutes(15), "a-different-key-that-the-api-does-not-trust-0123456789"));

        using var expiredResponse = await expired.GetAsync("/api/roles", CancellationToken);
        using var foreignResponse = await foreign.GetAsync("/api/roles", CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, expiredResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, foreignResponse.StatusCode);
    }

    [Fact]
    public async Task HealthAndOpenApi_StayAnonymous_AndOpenApiDeclaresBearer()
    {
        using var client = _factory.CreateAnonymousClient();

        using var health = await client.GetAsync("/health", CancellationToken);
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", CancellationToken));

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        var scheme = document.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
    }

    private static MultipartFormDataContent PdfContent()
    {
        var file = new ByteArrayContent(TestPdfFactory.SamplePurchaseOrder());
        file.Headers.ContentType = new("application/pdf");
        return new MultipartFormDataContent { { file, "file", "synthetic.pdf" } };
    }
}
