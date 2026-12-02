using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.Contracts;

/// <summary>Self-registration. No role can be requested: new accounts are Viewers.</summary>
public sealed record RegisterRequest(string? UserName, string? Email, string? DisplayName, string? Password);

/// <summary>Login with user name or e-mail address.</summary>
public sealed record LoginRequest(string? Login, string? Password);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>Administrator account creation.</summary>
public sealed record CreateUserRequest(string? UserName, string? Email, string? DisplayName, string? Password, IReadOnlyList<string>? Roles);

/// <summary>The complete new role set of a user.</summary>
public sealed record SetRolesRequest(IReadOnlyList<string>? Roles);

/// <summary>
/// A successful login or refresh. The refresh token is not in the body: it is set as an HTTP-only cookie scoped to
/// <c>/api/auth</c>. Keep the access token in memory and send it as <c>Authorization: Bearer</c>.
/// </summary>
public sealed record SessionResponse(string AccessToken, string TokenType, DateTimeOffset ExpiresAt, UserResponse User);

/// <summary>A user (never contains password hashes or tokens).</summary>
public sealed record UserResponse(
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
    string Version)
{
    public static UserResponse From(UserSummary user) => new(
        user.Id, user.UserName, user.Email, user.DisplayName, user.IsActive, user.IsLockedOut, user.Roles, user.Permissions,
        user.CreatedAt, user.UpdatedAt, user.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>One page of results.</summary>
public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

/// <summary>A role and the permissions it grants.</summary>
public sealed record RoleResponse(string Name, IReadOnlyList<string> Permissions);
