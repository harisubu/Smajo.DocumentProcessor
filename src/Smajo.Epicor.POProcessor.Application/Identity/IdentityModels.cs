namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>A user account as the identity use cases see it (never exposes the password hash to API callers).</summary>
public sealed record UserAccount
{
    public required Guid Id { get; init; }

    public required string UserName { get; init; }

    public required string Email { get; init; }

    public required string DisplayName { get; init; }

    public required string PasswordHash { get; init; }

    public required bool IsActive { get; init; }

    /// <summary>Changes on password, role and activation changes.</summary>
    public required Guid SecurityStamp { get; init; }

    public required int FailedLoginCount { get; init; }

    public required DateTimeOffset? LockoutEndAt { get; init; }

    public required IReadOnlyList<string> Roles { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The administrator who created the account; null for self-registration and bootstrap.</summary>
    public Guid? CreatedBy { get; init; }

    public DateTimeOffset? UpdatedAt { get; init; }

    /// <summary>Optimistic concurrency token (as read).</summary>
    public uint Version { get; init; }

    public bool IsLockedOut(DateTimeOffset now) => LockoutEndAt is { } end && end > now;

    public bool IsInRole(string role) => Roles.Contains(role, StringComparer.Ordinal);
}

/// <summary>A stored refresh token (only its hash is persisted).</summary>
public sealed record RefreshTokenRecord(
    Guid Id,
    Guid UserId,
    string TokenHash,
    Guid FamilyId,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt,
    string? RevokedReason);

/// <summary>A signed access token.</summary>
public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

/// <summary>The public view of a user.</summary>
public sealed record UserSummary(
    Guid Id,
    string UserName,
    string Email,
    string DisplayName,
    bool IsActive,
    bool IsLockedOut,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    uint Version);

/// <summary>
/// The result of a login or refresh. <see cref="RefreshToken"/> is the raw value, handed to the client once (HTTP-only
/// cookie) and never stored or logged.
/// </summary>
public sealed record AuthenticatedSession(
    AccessToken AccessToken,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    UserSummary User);

/// <summary>Filter and paging for the user list.</summary>
public sealed record UserSearch(string? Text, bool? IsActive, string? Role, int Page, int PageSize);

/// <summary>One page of results.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);
