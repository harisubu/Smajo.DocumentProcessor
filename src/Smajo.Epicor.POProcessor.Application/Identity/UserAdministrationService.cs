using Microsoft.Extensions.Logging;
using Smajo.Epicor.POProcessor.Application.Abstractions;
using Smajo.Epicor.POProcessor.Application.Exceptions;
using Smajo.Epicor.POProcessor.Domain.Identity;

namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>
/// Administrator-only user management: list, create, assign roles, activate and deactivate. Every change is audited,
/// changes the user's security stamp and ends the user's sessions, and the last active Administrator cannot be
/// demoted or deactivated. Callers are authorised by the API (permission <see cref="Permissions.UsersManage"/>).
/// </summary>
public sealed partial class UserAdministrationService
{
    public const int MaxPageSize = 100;

    private readonly IUserStore _users;
    private readonly IRefreshTokenStore _refreshTokens;
    private readonly IAuditWriter _audit;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly AuthenticationService _accounts;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<UserAdministrationService> _logger;

    public UserAdministrationService(
        IUserStore users,
        IRefreshTokenStore refreshTokens,
        IAuditWriter audit,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        AuthenticationService accounts,
        TimeProvider timeProvider,
        ILogger<UserAdministrationService> logger)
    {
        _users = users;
        _refreshTokens = refreshTokens;
        _audit = audit;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _accounts = accounts;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>All role names, in seeded order.</summary>
    public static IReadOnlyList<string> RoleNames { get; } = Roles.All.Select(role => role.Name).ToList();

    public async Task<PagedResult<UserSummary>> SearchAsync(UserSearch search, CancellationToken cancellationToken)
    {
        if (search.Role is not null)
        {
            ValidateRoles([search.Role]);
        }

        var normalized = search with
        {
            Page = Math.Max(1, search.Page),
            PageSize = Math.Clamp(search.PageSize, 1, MaxPageSize),
            Text = string.IsNullOrWhiteSpace(search.Text) ? null : search.Text.Trim(),
        };
        var page = await _users.SearchAsync(normalized, cancellationToken);
        var now = Now;
        return new PagedResult<UserSummary>(
            page.Items.Select(user => AccountRules.ToSummary(user, now)).ToList(), page.Page, page.PageSize, page.TotalCount);
    }

    public async Task<UserSummary> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        AccountRules.ToSummary(await LoadAsync(userId, expectedVersion: null, cancellationToken), Now);

    /// <summary>Creates an account with the given roles (for example when self-registration is disabled).</summary>
    public async Task<UserSummary> CreateAsync(
        string? userName, string? email, string? displayName, string? password, IReadOnlyList<string>? roles, CancellationToken cancellationToken)
    {
        var validRoles = ValidateRoles(roles is { Count: > 0 } ? roles : [Roles.Viewer]);
        var user = await _accounts.CreateUserAsync(userName, email, displayName, password, validRoles, _currentUser.UserId, cancellationToken);
        _audit.Add(Audit("User.Created", user.Id, new { user.UserName, user.Email, Roles = validRoles }));
        await _accounts.SaveNewUserAsync(cancellationToken);
        LogUserChanged("Created");

        // Re-read: the stored version (ETag) is assigned by the database on insert.
        return AccountRules.ToSummary(await _users.FindByIdAsync(user.Id, cancellationToken) ?? user, Now);
    }

    /// <summary>Replaces the user's role set. <c>expectedVersion</c> is the version the caller read (If-Match); null skips the check.</summary>
    public async Task<UserSummary> SetRolesAsync(Guid userId, IReadOnlyList<string>? roles, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var newRoles = ValidateRoles(roles ?? []);
        var user = await LoadAsync(userId, expectedVersion, cancellationToken);
        if (user.Roles.Order(StringComparer.Ordinal).SequenceEqual(newRoles, StringComparer.Ordinal))
        {
            return AccountRules.ToSummary(user, Now);
        }

        if (user.IsActive && user.IsInRole(Roles.Administrator) && !newRoles.Contains(Roles.Administrator, StringComparer.Ordinal))
        {
            await EnsureNotLastAdministratorAsync(cancellationToken);
        }

        var updated = user with { Roles = newRoles, SecurityStamp = Guid.NewGuid(), UpdatedAt = Now };
        _users.Update(updated, _currentUser.UserId);
        _audit.Add(Audit("User.RolesChanged", user.Id, new { OldRoles = user.Roles, NewRoles = newRoles }));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _refreshTokens.RevokeAllForUserAsync(user.Id, Now, "RolesChanged", cancellationToken);
        LogUserChanged("RolesChanged");
        return AccountRules.ToSummary(await LoadAsync(userId, null, cancellationToken), Now);
    }

    /// <summary>Deactivates (true) or reactivates (false) an account. Reactivation also clears a lockout.</summary>
    public async Task<UserSummary> SetActiveAsync(Guid userId, bool isActive, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var user = await LoadAsync(userId, expectedVersion, cancellationToken);
        if (user.IsActive == isActive)
        {
            return AccountRules.ToSummary(user, Now);
        }

        if (!isActive && user.IsInRole(Roles.Administrator))
        {
            await EnsureNotLastAdministratorAsync(cancellationToken);
        }

        var updated = user with
        {
            IsActive = isActive,
            SecurityStamp = Guid.NewGuid(),
            FailedLoginCount = 0,
            LockoutEndAt = isActive ? null : user.LockoutEndAt,
            UpdatedAt = Now,
        };
        _users.Update(updated, _currentUser.UserId);
        _audit.Add(Audit(isActive ? "User.Activated" : "User.Deactivated", user.Id, null));
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        if (!isActive)
        {
            await _refreshTokens.RevokeAllForUserAsync(user.Id, Now, "Deactivated", cancellationToken);
        }

        LogUserChanged(isActive ? "Activated" : "Deactivated");
        return AccountRules.ToSummary(await LoadAsync(userId, null, cancellationToken), Now);
    }

    private static List<string> ValidateRoles(IEnumerable<string> roles)
    {
        var result = new List<string>();
        foreach (var role in roles)
        {
            var known = RoleNames.FirstOrDefault(name => string.Equals(name, role?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new IdentityException(IdentityError.UnknownRole, $"Unknown role. Valid roles: {string.Join(", ", RoleNames)}.");
            if (!result.Contains(known, StringComparer.Ordinal))
            {
                result.Add(known);
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private async Task<UserAccount> LoadAsync(Guid userId, uint? expectedVersion, CancellationToken cancellationToken)
    {
        var user = await _users.FindByIdAsync(userId, cancellationToken) ?? throw new NotFoundException("The user does not exist.");
        if (expectedVersion is { } version && version != user.Version)
        {
            throw new ConcurrencyConflictException();
        }

        return user;
    }

    private async Task EnsureNotLastAdministratorAsync(CancellationToken cancellationToken)
    {
        if (await _users.CountActiveUsersInRoleAsync(Roles.Administrator, cancellationToken) <= 1)
        {
            throw new IdentityException(IdentityError.LastAdministrator, "The last active Administrator cannot be demoted or deactivated.");
        }
    }

    private AuditEntry Audit(string eventType, Guid userId, object? data) =>
        new(eventType, "User", userId.ToString(), AuditActor.ForUser(_currentUser.UserId, _currentUser.Roles), Now, _currentUser.CorrelationId, data);

    private DateTimeOffset Now => _timeProvider.GetUtcNow();

    [LoggerMessage(Level = LogLevel.Information, Message = "User administration: {Change}")]
    private partial void LogUserChanged(string change);
}
