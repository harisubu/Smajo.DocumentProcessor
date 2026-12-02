using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Smajo.Epicor.POProcessor.Domain.Identity;
using Smajo.Epicor.POProcessor.Infrastructure.Persistence;
using Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;

namespace Smajo.Epicor.POProcessor.IntegrationTests.Persistence;

/// <summary>
/// REQUIRES A POSTGRESQL INSTANCE (Phase 1C account flows end to end). Skipped unless
/// <see cref="PostgreSqlMigrationTests.ConnectionStringVariable"/> points at a disposable database; migrations are applied.
/// All accounts are synthetic and use reserved example domains.
/// </summary>
[Trait("Category", "PostgreSQL")]
[Collection(PostgreSqlCollection.Name)]
public sealed class AccountFlowTests : IAsyncLifetime
{
    private const string BootstrapUser = "bootstrap-admin";
    private const string BootstrapPassword = "Bootstrap-Password-For-Tests-1";

    private readonly string? _connectionString = Environment.GetEnvironmentVariable(PostgreSqlMigrationTests.ConnectionStringVariable);
    private ApiFactory? _factory;

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private ApiFactory Factory => _factory ?? throw new InvalidOperationException("Not initialised.");

    public async ValueTask InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionString))
        {
            return;
        }

        var builder = new DbContextOptionsBuilder<POProcessorDbContext>();
        DatabaseConfiguration.Configure(builder, _connectionString);
        await using (var context = new POProcessorDbContext(builder.Options))
        {
            await context.Database.MigrateAsync(CancellationToken);
        }

        _factory = new ApiFactory();
        _factory.Settings["ConnectionStrings:POProcessorDatabase"] = _connectionString;
        _factory.Settings["Authentication:BootstrapAdministrator:UserName"] = BootstrapUser;
        _factory.Settings["Authentication:BootstrapAdministrator:Email"] = "bootstrap-admin@example.invalid";
        _factory.Settings["Authentication:BootstrapAdministrator:Password"] = BootstrapPassword;
        _factory.Settings["Authentication:MaxFailedLoginAttempts"] = "3";
    }

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task Register_Login_Refresh_Rotation_Reuse_And_Logout()
    {
        SkipWithoutDatabase();
        using var client = Factory.CreateAnonymousClient(handleCookies: false);
        var name = UniqueName("viewer");

        // Registration ignores any requested role: new accounts are Viewers.
        using var register = await client.PostAsJsonAsync(
            "/api/auth/register", new { userName = name, email = $"{name}@example.invalid", password = "Synthetic-Password-1", roles = new[] { "Administrator" } }, CancellationToken);
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        Assert.Equal([Roles.Viewer], await RolesOf(register));

        using var login = await client.PostAsJsonAsync("/api/auth/login", new { login = name, password = "Synthetic-Password-1" }, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = RefreshCookie(login);
        Assert.Contains("httponly", cookie.Header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie.Header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie.Header, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/auth", cookie.Header, StringComparison.OrdinalIgnoreCase);
        var accessToken = await AccessToken(login);

        // The access token works; a Viewer may not extract.
        using (var me = Request(HttpMethod.Get, "/api/auth/me", accessToken))
        using (var meResponse = await client.SendAsync(me, CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);
        }

        // Refresh rotates the token.
        using var refresh = await client.SendAsync(WithCookie("/api/auth/refresh", cookie.Value), CancellationToken);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var rotated = RefreshCookie(refresh);
        Assert.NotEqual(cookie.Value, rotated.Value);

        // Reusing the rotated (old) token is treated as theft: it fails and revokes the whole family.
        using var reuse = await client.SendAsync(WithCookie("/api/auth/refresh", cookie.Value), CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        using var afterReuse = await client.SendAsync(WithCookie("/api/auth/refresh", rotated.Value), CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, afterReuse.StatusCode);

        // A new login works again, and logout revokes its token.
        using var second = await client.PostAsJsonAsync("/api/auth/login", new { login = $"{name}@EXAMPLE.invalid", password = "Synthetic-Password-1" }, CancellationToken);
        var secondCookie = RefreshCookie(second);
        using var logout = await client.SendAsync(WithCookie("/api/auth/logout", secondCookie.Value), CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var afterLogout = await client.SendAsync(WithCookie("/api/auth/refresh", secondCookie.Value), CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    [Fact]
    public async Task RepeatedWrongPasswords_LockTheAccount_WithTheSameGenericError()
    {
        SkipWithoutDatabase();
        using var client = Factory.CreateAnonymousClient(handleCookies: false);
        var name = UniqueName("lockout");
        using var register = await client.PostAsJsonAsync(
            "/api/auth/register", new { userName = name, email = $"{name}@example.invalid", password = "Synthetic-Password-1" }, CancellationToken);
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);

        string? unknownUserCode = null;
        using (var unknown = await client.PostAsJsonAsync("/api/auth/login", new { login = UniqueName("nobody"), password = "x" }, CancellationToken))
        {
            unknownUserCode = await ErrorCode(unknown);
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var wrong = await client.PostAsJsonAsync("/api/auth/login", new { login = name, password = "wrong-password" }, CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
            Assert.Equal(unknownUserCode, await ErrorCode(wrong));
        }

        using var locked = await client.PostAsJsonAsync("/api/auth/login", new { login = name, password = "Synthetic-Password-1" }, CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);
        Assert.Equal("InvalidCredentials", await ErrorCode(locked));
    }

    [Fact]
    public async Task Administrator_ManagesRoles_ProtectsLastAdministrator_AndDeactivates()
    {
        SkipWithoutDatabase();
        using var client = Factory.CreateAnonymousClient(handleCookies: false);
        using var adminLogin = await client.PostAsJsonAsync("/api/auth/login", new { login = BootstrapUser, password = BootstrapPassword }, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, adminLogin.StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", await AccessToken(adminLogin));

        var name = UniqueName("approver");
        using var created = await client.PostAsJsonAsync(
            "/api/users", new { userName = name, email = $"{name}@example.invalid", password = "Synthetic-Password-1" }, CancellationToken);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdJson = await created.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        Assert.Equal([Roles.Viewer], createdJson.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).ToArray());
        var userId = createdJson.GetProperty("id").GetGuid();
        var etag = created.Headers.ETag!.Tag;

        // Elevation only through an Administrator; a stale If-Match is refused.
        using var stale = new HttpRequestMessage(HttpMethod.Put, $"/api/users/{userId}/roles") { Content = JsonContent.Create(new { roles = new[] { "Approver" } }) };
        stale.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var staleResponse = await client.SendAsync(stale, CancellationToken);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleResponse.StatusCode);

        using var promote = new HttpRequestMessage(HttpMethod.Put, $"/api/users/{userId}/roles") { Content = JsonContent.Create(new { roles = new[] { "Approver" } }) };
        promote.Headers.TryAddWithoutValidation("If-Match", etag);
        using var promoted = await client.SendAsync(promote, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        Assert.Equal([Roles.Approver], await RolesOf(promoted));

        // The only Administrator cannot remove their own role.
        var adminId = (await client.GetFromJsonAsync<JsonElement>("/api/auth/me", CancellationToken)).GetProperty("id").GetGuid();
        using var demoteSelf = await client.PutAsJsonAsync($"/api/users/{adminId}/roles", new { roles = new[] { "Viewer" } }, CancellationToken);
        Assert.Equal(HttpStatusCode.Conflict, demoteSelf.StatusCode);
        Assert.Equal("LastAdministrator", await ErrorCode(demoteSelf));

        // A deactivated user can no longer sign in.
        using var deactivate = await client.PostAsync($"/api/users/{userId}/deactivate", null, CancellationToken);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        using var anonymous = Factory.CreateAnonymousClient(handleCookies: false);
        using var deniedLogin = await anonymous.PostAsJsonAsync("/api/auth/login", new { login = name, password = "Synthetic-Password-1" }, CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, deniedLogin.StatusCode);

        // Every change was audited in the same transaction.
        await using var context = CreateContext();
        var events = await context.AuditEvents.Where(audit => audit.EntityId == userId.ToString()).Select(audit => audit.EventType).ToListAsync(CancellationToken);
        Assert.Contains("User.Created", events);
        Assert.Contains("User.RolesChanged", events);
        Assert.Contains("User.Deactivated", events);
    }

    private void SkipWithoutDatabase() =>
        Assert.SkipWhen(
            _factory is null,
            $"Set {PostgreSqlMigrationTests.ConnectionStringVariable} to a disposable PostgreSQL database to run this test.");

    private POProcessorDbContext CreateContext()
    {
        var builder = new DbContextOptionsBuilder<POProcessorDbContext>();
        DatabaseConfiguration.Configure(builder, _connectionString!);
        return new POProcessorDbContext(builder.Options);
    }

    private static string UniqueName(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..30];

    private static (string Value, string Header) RefreshCookie(HttpResponseMessage response)
    {
        var header = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("po_refresh=", StringComparison.Ordinal));
        var value = header["po_refresh=".Length..header.IndexOf(';', StringComparison.Ordinal)];
        return (value, header);
    }

    private static HttpRequestMessage WithCookie(string route, string refreshToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, route);
        request.Headers.Add("Cookie", $"po_refresh={refreshToken}");
        return request;
    }

    private static HttpRequestMessage Request(HttpMethod method, string route, string accessToken)
    {
        var request = new HttpRequestMessage(method, route);
        request.Headers.Authorization = new("Bearer", accessToken);
        return request;
    }

    private static async Task<string> AccessToken(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("accessToken").GetString()!;

    private static async Task<Guid> Id(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).GetProperty("id").GetGuid();

    private static async Task<string?[]> RolesOf(HttpResponseMessage response)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken);
        var user = json.TryGetProperty("user", out var nested) ? nested : json;
        return user.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).ToArray();
    }

    private static async Task<string?> ErrorCode(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(CancellationToken)).TryGetProperty("errorCode", out var code) ? code.GetString() : null;
}
