using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Identity;

namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>
/// Registration, login, token refresh, logout and password change.
/// </summary>
/// <remarks>
/// Security rules: one generic error for every login failure (no account enumeration); lockout after repeated failures;
/// refresh tokens are random, stored only as hashes, rotated on every use, and reuse of a rotated token revokes the
/// whole session family. Registration always assigns <see cref="Roles.Viewer"/>; the request cannot choose a role.
/// Logs never contain user names, e-mail addresses, passwords or tokens.
/// </remarks>
public sealed partial class AuthenticationService
{
    private const string RotatedReason = "Rotated";

    // Verified for unknown users, so a failed login takes about as long whether or not the account exists.
    private static string? s_timingEqualizationHash;

    private readonly IUserStore _users;
    private readonly IRefreshTokenStore _refreshTokens;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IAccessTokenIssuer _accessTokens;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _timeProvider;
    private readonly AccountSecurityOptions _options;
    private readonly ILogger<AuthenticationService> _logger;

    public AuthenticationService(
        IUserStore users,
        IRefreshTokenStore refreshTokens,
        IPasswordHasher passwordHasher,
        IAccessTokenIssuer accessTokens,
        IAuditWriter audit,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        TimeProvider timeProvider,
        IOptions<AccountSecurityOptions> options,
        ILogger<AuthenticationService> logger)
    {
        _users = users;
        _refreshTokens = refreshTokens;
        _passwordHasher = passwordHasher;
        _accessTokens = accessTokens;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>Self-registration. The new account always has the Viewer role.</summary>
    public async Task<UserSummary> RegisterAsync(string? userName, string? email, string? displayName, string? password, CancellationToken cancellationToken)
    {
        if (!_options.AllowSelfRegistration)
        {
            throw new IdentityException(IdentityError.RegistrationDisabled, "Self-registration is disabled. Ask an administrator for an account.");
        }

        var user = await CreateUserAsync(userName, email, displayName, password, [Roles.Viewer], createdBy: null, cancellationToken);
        _audit.Add(Audit("User.Registered", user, AuditActor.ForUser(user.Id, user.Roles), new { user.UserName, user.Email, user.Roles }));
        await SaveNewUserAsync(cancellationToken);
        LogRegistered();

        // Re-read: the stored version is assigned by the database on insert.
        return AccountRules.ToSummary(await _users.FindByIdAsync(user.Id, cancellationToken) ?? user, Now);
    }

    /// <summary>Verifies the credentials and starts a new session (new refresh-token family).</summary>
    public async Task<AuthenticatedSession> LoginAsync(string? login, string? password, CancellationToken cancellationToken)
    {
        var now = Now;
        var user = string.IsNullOrWhiteSpace(login) ? null : await _users.FindByLoginAsync(AccountRules.Normalize(login), cancellationToken);
        if (user is null || string.IsNullOrEmpty(password))
        {
            _passwordHasher.Verify(TimingEqualizationHash(), password ?? string.Empty);
            LogLoginFailed("UnknownUserOrMissingPassword");
            throw IdentityException.InvalidCredentials();
        }

        if (!user.IsActive || user.IsLockedOut(now))
        {
            var reason = user.IsActive ? "LockedOut" : "Inactive";
            _audit.Add(Audit("User.LoginFailed", user, AuditActor.ForUser(user.Id, user.Roles), new { Reason = reason }));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
            LogLoginFailed(reason);
            throw IdentityException.InvalidCredentials();
        }

        var verification = _passwordHasher.Verify(user.PasswordHash, password);
        if (verification == PasswordVerification.Failed)
        {
            await RecordFailedLoginAsync(user, now, cancellationToken);
            throw IdentityException.InvalidCredentials();
        }

        var updated = user with
        {
            FailedLoginCount = 0,
            LockoutEndAt = null,
            PasswordHash = verification == PasswordVerification.SuccessRehashNeeded ? _passwordHasher.Hash(password) : user.PasswordHash,
        };
        if (updated != user)
        {
            _users.Update(updated);
        }

        var session = StartSession(updated, Guid.NewGuid(), now);
        _audit.Add(Audit("User.LoginSucceeded", updated, AuditActor.ForUser(updated.Id, updated.Roles), null));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogLoginSucceeded();
        return session.Session;
    }

    /// <summary>
    /// Exchanges a refresh token for a new access token and a new refresh token. A token that was already rotated
    /// is treated as stolen: the whole family is revoked.
    /// </summary>
    public async Task<AuthenticatedSession> RefreshAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw IdentityException.InvalidRefreshToken();
        }

        var now = Now;
        var stored = await _refreshTokens.FindByHashAsync(AccountRules.HashToken(refreshToken), cancellationToken);
        if (stored is null)
        {
            LogRefreshRejected("Unknown");
            throw IdentityException.InvalidRefreshToken();
        }

        if (stored.RevokedAt is not null)
        {
            if (stored.RevokedReason == RotatedReason)
            {
                await RevokeFamilyForReuseAsync(stored, now, cancellationToken);
            }

            LogRefreshRejected("Revoked");
            throw IdentityException.InvalidRefreshToken();
        }

        if (stored.ExpiresAt <= now)
        {
            LogRefreshRejected("Expired");
            throw IdentityException.InvalidRefreshToken();
        }

        var user = await _users.FindByIdAsync(stored.UserId, cancellationToken);
        if (user is null || !user.IsActive || user.IsLockedOut(now))
        {
            await _refreshTokens.RevokeFamilyAsync(stored.FamilyId, now, "AccountUnavailable", cancellationToken);
            LogRefreshRejected("AccountUnavailable");
            throw IdentityException.InvalidRefreshToken();
        }

        var rotated = await _unitOfWork.ExecuteInTransactionAsync<AuthenticatedSession?>(
            async ct =>
            {
                // Conditional revoke: of two concurrent refreshes with the same token only one wins.
                if (!await _refreshTokens.TryRevokeAsync(stored.Id, now, RotatedReason, ct))
                {
                    return null;
                }

                var started = StartSession(user, stored.FamilyId, now);
                await _unitOfWork.SaveChangesAsync(ct);
                await _refreshTokens.SetReplacedByAsync(stored.Id, started.TokenId, ct);
                return started.Session;
            },
            cancellationToken);

        if (rotated is null)
        {
            await RevokeFamilyForReuseAsync(stored, now, cancellationToken);
            LogRefreshRejected("ConcurrentReuse");
            throw IdentityException.InvalidRefreshToken();
        }

        return rotated;
    }

    /// <summary>Ends the session of the given refresh token. Unknown or already revoked tokens are ignored.</summary>
    public async Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var stored = await _refreshTokens.FindByHashAsync(AccountRules.HashToken(refreshToken), cancellationToken);
        if (stored is not null && await _refreshTokens.TryRevokeAsync(stored.Id, Now, "Logout", cancellationToken))
        {
            _audit.Add(new AuditEntry(
                "User.LoggedOut", "User", stored.UserId.ToString(), new AuditActor(Domain.Workflow.ActorType.User, stored.UserId, []), Now, _currentUser.CorrelationId));
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Changes the caller's password and ends all of the caller's sessions.</summary>
    public async Task ChangePasswordAsync(string? currentPassword, string? newPassword, CancellationToken cancellationToken)
    {
        var user = await _users.FindByIdAsync(_currentUser.UserId, cancellationToken)
            ?? throw new NotFoundException("The user does not exist.");
        if (string.IsNullOrEmpty(currentPassword) || _passwordHasher.Verify(user.PasswordHash, currentPassword) == PasswordVerification.Failed)
        {
            throw new IdentityException(IdentityError.CurrentPasswordIncorrect, "The current password is incorrect.");
        }

        AccountRules.ValidatePassword(newPassword, user.UserName, _options.MinimumPasswordLength);
        var now = Now;
        var updated = user with { PasswordHash = _passwordHasher.Hash(newPassword!), SecurityStamp = Guid.NewGuid(), UpdatedAt = now };
        _users.Update(updated);
        _audit.Add(Audit("User.PasswordChanged", updated, AuditActor.ForUser(user.Id, user.Roles), null));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _refreshTokens.RevokeAllForUserAsync(user.Id, now, "PasswordChanged", cancellationToken);
    }

    /// <summary>The caller's profile, roles and permissions.</summary>
    public async Task<UserSummary> GetCurrentUserAsync(CancellationToken cancellationToken)
    {
        var user = await _users.FindByIdAsync(_currentUser.UserId, cancellationToken)
            ?? throw new NotFoundException("The user does not exist.");
        return AccountRules.ToSummary(user, Now);
    }

    /// <summary>Validates and stages a new user (shared with administrator account creation and bootstrap).</summary>
    internal async Task<UserAccount> CreateUserAsync(
        string? userName, string? email, string? displayName, string? password, IReadOnlyList<string> roles, Guid? createdBy, CancellationToken cancellationToken)
    {
        var validUserName = AccountRules.ValidateUserName(userName);
        var validEmail = AccountRules.ValidateEmail(email);
        var validDisplayName = AccountRules.ValidateDisplayName(displayName, validUserName);
        AccountRules.ValidatePassword(password, validUserName, _options.MinimumPasswordLength);

        if (await _users.ExistsAsync(AccountRules.Normalize(validUserName), AccountRules.Normalize(validEmail), cancellationToken))
        {
            throw AccountAlreadyExists();
        }

        var user = new UserAccount
        {
            Id = Guid.CreateVersion7(),
            UserName = validUserName,
            Email = validEmail,
            DisplayName = validDisplayName,
            PasswordHash = _passwordHasher.Hash(password!),
            IsActive = true,
            SecurityStamp = Guid.NewGuid(),
            FailedLoginCount = 0,
            LockoutEndAt = null,
            Roles = roles,
            CreatedAt = Now,
            CreatedBy = createdBy,
        };
        _users.Add(user);
        return user;
    }

    /// <summary>Commits a staged new user; a concurrent insert of the same name surfaces as <see cref="IdentityError.AccountAlreadyExists"/>.</summary>
    internal async Task SaveNewUserAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateKeyException)
        {
            throw AccountAlreadyExists();
        }
    }

    private static IdentityException AccountAlreadyExists() =>
        new(IdentityError.AccountAlreadyExists, "An account with this user name or e-mail address already exists.");

    private async Task RecordFailedLoginAsync(UserAccount user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var failures = user.FailedLoginCount + 1;
        var lockedOut = failures >= _options.MaxFailedLoginAttempts;
        _users.Update(user with
        {
            FailedLoginCount = lockedOut ? 0 : failures,
            LockoutEndAt = lockedOut ? now.AddMinutes(_options.LockoutMinutes) : user.LockoutEndAt,
        });
        _audit.Add(Audit(lockedOut ? "User.LockedOut" : "User.LoginFailed", user, AuditActor.ForUser(user.Id, user.Roles), new { Reason = "WrongPassword", Failures = failures }));
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ConcurrencyConflictException)
        {
            // A parallel login attempt updated the counter first; the attempt is still refused.
        }

        LogLoginFailed(lockedOut ? "LockedOutNow" : "WrongPassword");
    }

    private async Task RevokeFamilyForReuseAsync(RefreshTokenRecord stored, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var revoked = await _refreshTokens.RevokeFamilyAsync(stored.FamilyId, now, "ReuseDetected", cancellationToken);
        _audit.Add(new AuditEntry(
            "User.RefreshTokenReuseDetected", "User", stored.UserId.ToString(), AuditActor.System, now, _currentUser.CorrelationId,
            new { stored.FamilyId, RevokedTokens = revoked }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        LogReuseDetected();
    }

    private (AuthenticatedSession Session, Guid TokenId) StartSession(UserAccount user, Guid familyId, DateTimeOffset now)
    {
        var accessToken = _accessTokens.Issue(user, now, TimeSpan.FromMinutes(_options.AccessTokenLifetimeMinutes));
        var refreshToken = AccountRules.NewRefreshToken();
        var expiresAt = now.AddDays(_options.RefreshTokenLifetimeDays);
        var tokenId = Guid.CreateVersion7();
        _refreshTokens.Add(new RefreshTokenRecord(tokenId, user.Id, AccountRules.HashToken(refreshToken), familyId, now, expiresAt, null, null));
        return (new AuthenticatedSession(accessToken, refreshToken, expiresAt, AccountRules.ToSummary(user, now)), tokenId);
    }

    private string TimingEqualizationHash() =>
        s_timingEqualizationHash ??= _passwordHasher.Hash(Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)));

    private AuditEntry Audit(string eventType, UserAccount user, AuditActor actor, object? data) =>
        new(eventType, "User", user.Id.ToString(), actor, Now, _currentUser.CorrelationId, data);

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    [LoggerMessage(Level = LogLevel.Information, Message = "User registered")]
    private partial void LogRegistered();

    [LoggerMessage(Level = LogLevel.Information, Message = "Login succeeded")]
    private partial void LogLoginSucceeded();

    [LoggerMessage(Level = LogLevel.Information, Message = "Login failed ({Reason})")]
    private partial void LogLoginFailed(string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Refresh rejected ({Reason})")]
    private partial void LogRefreshRejected(string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refresh-token reuse detected; the token family was revoked")]
    private partial void LogReuseDetected();
}
