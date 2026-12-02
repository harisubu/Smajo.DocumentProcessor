using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Domain.Identity;

namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>
/// Creates the first Administrator from configuration (secrets / environment variables) when no active Administrator
/// exists. Does nothing otherwise, so the configured password can never overwrite an existing account.
/// </summary>
public sealed partial class AdministratorBootstrapService
{
    private readonly IUserStore _users;
    private readonly AuthenticationService _accounts;
    private readonly IAuditWriter _audit;
    private readonly TimeProvider _timeProvider;
    private readonly BootstrapAdministratorOptions _options;
    private readonly ILogger<AdministratorBootstrapService> _logger;

    public AdministratorBootstrapService(
        IUserStore users,
        AuthenticationService accounts,
        IAuditWriter audit,
        TimeProvider timeProvider,
        IOptions<AccountSecurityOptions> options,
        ILogger<AdministratorBootstrapService> logger)
    {
        _users = users;
        _accounts = accounts;
        _audit = audit;
        _timeProvider = timeProvider;
        _options = options.Value.BootstrapAdministrator;
        _logger = logger;
    }

    /// <summary>Returns true when an Administrator was created.</summary>
    public async Task<bool> EnsureAdministratorAsync(CancellationToken cancellationToken)
    {
        if (!_options.IsConfigured)
        {
            return false;
        }

        if (await _users.CountActiveUsersInRoleAsync(Roles.Administrator, cancellationToken) > 0)
        {
            LogSkipped();
            return false;
        }

        var user = await _accounts.CreateUserAsync(
            _options.UserName, _options.Email, _options.DisplayName, _options.Password, [Roles.Administrator], createdBy: null, cancellationToken);
        _audit.Add(new AuditEntry(
            "User.BootstrapAdministratorCreated", "User", user.Id.ToString(), AuditActor.System, _timeProvider.GetUtcNow(), null,
            new { user.UserName, user.Email, user.Roles }));
        await _accounts.SaveNewUserAsync(cancellationToken);
        LogCreated();
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Bootstrap Administrator created")]
    private partial void LogCreated();

    [LoggerMessage(Level = LogLevel.Information, Message = "Bootstrap Administrator not needed: an active Administrator exists")]
    private partial void LogSkipped();
}
