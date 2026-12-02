using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Identity;
using IPasswordHasher = Smajo.Epicor.POProcessor.Application.Identity.IPasswordHasher;
using PasswordVerification = Smajo.Epicor.POProcessor.Application.Identity.PasswordVerification;

namespace Smajo.Epicor.POProcessor.API.Security;

/// <summary>
/// Password hashing with the ASP.NET Core Identity hasher (PBKDF2-HMAC-SHA512, salted, versioned format; part of the
/// shared framework, no extra package).
/// </summary>
internal sealed class AspNetPasswordHasher : IPasswordHasher
{
    private static readonly UserAccount HashContext = new()
    {
        Id = Guid.Empty,
        UserName = "-",
        Email = "-",
        DisplayName = "-",
        PasswordHash = "-",
        IsActive = false,
        SecurityStamp = Guid.Empty,
        FailedLoginCount = 0,
        LockoutEndAt = null,
        Roles = [],
        CreatedAt = DateTimeOffset.UnixEpoch,
    };

    private readonly PasswordHasher<UserAccount> _hasher = new();

    public string Hash(string password) => _hasher.HashPassword(HashContext, password);

    public PasswordVerification Verify(string hash, string password)
    {
        try
        {
            return _hasher.VerifyHashedPassword(HashContext, hash, password) switch
            {
                PasswordVerificationResult.Success => PasswordVerification.Success,
                PasswordVerificationResult.SuccessRehashNeeded => PasswordVerification.SuccessRehashNeeded,
                _ => PasswordVerification.Failed,
            };
        }
        catch (FormatException)
        {
            return PasswordVerification.Failed;
        }
    }
}

/// <summary>The caller of the current HTTP request, from the validated access token.</summary>
internal sealed class HttpCurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _accessor;

    public HttpCurrentUser(IHttpContextAccessor accessor)
    {
        _accessor = accessor;
    }

    public bool IsAuthenticated => _accessor.HttpContext?.User.Identity?.IsAuthenticated == true;

    public Guid UserId =>
        Guid.TryParse(_accessor.HttpContext?.User.FindFirst(TokenClaims.Subject)?.Value, out var id)
            ? id
            : throw new InvalidOperationException("The request is not authenticated.");

    public IReadOnlyList<string> Roles =>
        _accessor.HttpContext?.User.FindAll(TokenClaims.Role).Select(claim => claim.Value).ToList() ?? [];

    public string? CorrelationId => _accessor.HttpContext?.TraceIdentifier;
}

/// <summary>Refresh-cookie settings (section <c>Authentication:RefreshCookie</c>).</summary>
public sealed class RefreshCookieOptions
{
    public const string SectionName = "Authentication:RefreshCookie";

    public string Name { get; set; } = "po_refresh";

    /// <summary>Strict by default. Use None only when the frontend is served from another site (requires HTTPS).</summary>
    public SameSiteMode SameSite { get; set; } = SameSiteMode.Strict;

    /// <summary>The cookie is only sent to the auth endpoints.</summary>
    public string Path { get; set; } = "/api/auth";
}

/// <summary>Creates the start-up Administrator from configuration, if needed.</summary>
internal sealed partial class AdministratorBootstrapHostedService : IHostedService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptions<AccountSecurityOptions> _options;
    private readonly ILogger<AdministratorBootstrapHostedService> _logger;

    public AdministratorBootstrapHostedService(
        IServiceScopeFactory scopes, IOptions<AccountSecurityOptions> options, ILogger<AdministratorBootstrapHostedService> logger)
    {
        _scopes = scopes;
        _options = options;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Without a configured bootstrap account nothing touches the database (hosts may run without one).
        if (!_options.Value.BootstrapAdministrator.IsConfigured)
        {
            return;
        }

        await using var scope = _scopes.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<AdministratorBootstrapService>().EnsureAdministratorAsync(cancellationToken);
        }
        catch (IdentityException exception)
        {
            // Configuration problem (for example a weak password); the host still starts, so it can be fixed.
            LogBootstrapFailed(exception.Error.ToString());
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Error, Message = "Bootstrap Administrator could not be created ({ErrorCode})")]
    private partial void LogBootstrapFailed(string errorCode);
}
