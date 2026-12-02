namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>
/// User persistence. Add/Update stage changes; <see cref="Abstractions.IUnitOfWork"/> commits them.
/// </summary>
public interface IUserStore
{
    Task<UserAccount?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Finds a user by normalised (upper-invariant) user name or e-mail address.</summary>
    Task<UserAccount?> FindByLoginAsync(string normalizedLogin, CancellationToken cancellationToken);

    Task<bool> ExistsAsync(string normalizedUserName, string normalizedEmail, CancellationToken cancellationToken);

    Task<PagedResult<UserAccount>> SearchAsync(UserSearch search, CancellationToken cancellationToken);

    /// <summary>Active users holding <paramref name="role"/> (used to protect the last Administrator).</summary>
    Task<int> CountActiveUsersInRoleAsync(string role, CancellationToken cancellationToken);

    void Add(UserAccount user);

    /// <summary>
    /// Stages the changed values and role set of a user previously read through this store. The commit fails with
    /// a concurrency conflict when the stored version differs from <see cref="UserAccount.Version"/>.
    /// <paramref name="changedBy"/> is recorded as the assigner of added roles.
    /// </summary>
    void Update(UserAccount user, Guid? changedBy = null);
}

/// <summary>Refresh-token persistence (hashes only).</summary>
public interface IRefreshTokenStore
{
    void Add(RefreshTokenRecord token);

    Task<RefreshTokenRecord?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken);

    /// <summary>
    /// Revokes the token if it is still active, immediately (not staged). Returns false if it was already revoked,
    /// so two concurrent refreshes with the same token cannot both succeed.
    /// </summary>
    Task<bool> TryRevokeAsync(Guid tokenId, DateTimeOffset revokedAt, string reason, CancellationToken cancellationToken);

    /// <summary>Records which token replaced a rotated one, immediately (not staged).</summary>
    Task SetReplacedByAsync(Guid tokenId, Guid replacedById, CancellationToken cancellationToken);

    /// <summary>Revokes every active token of a token family, immediately.</summary>
    Task<int> RevokeFamilyAsync(Guid familyId, DateTimeOffset revokedAt, string reason, CancellationToken cancellationToken);

    /// <summary>Revokes every active token of a user, immediately (logout everywhere).</summary>
    Task<int> RevokeAllForUserAsync(Guid userId, DateTimeOffset revokedAt, string reason, CancellationToken cancellationToken);
}

/// <summary>Result of verifying a password against a stored hash.</summary>
public enum PasswordVerification
{
    Failed = 0,
    Success = 1,

    /// <summary>Correct, but the hash uses outdated parameters and should be replaced.</summary>
    SuccessRehashNeeded = 2,
}

/// <summary>Salted, slow password hashing (implemented with the ASP.NET Core password hasher).</summary>
public interface IPasswordHasher
{
    string Hash(string password);

    PasswordVerification Verify(string hash, string password);
}

/// <summary>Issues signed access tokens (JWT).</summary>
public interface IAccessTokenIssuer
{
    AccessToken Issue(UserAccount user, DateTimeOffset issuedAt, TimeSpan lifetime);
}
