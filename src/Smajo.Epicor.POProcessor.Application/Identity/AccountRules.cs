using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>Validation, normalisation and token helpers shared by the identity use cases.</summary>
internal static partial class AccountRules
{
    public const int MaxUserNameLength = 100;
    public const int MaxEmailLength = 320;
    public const int MaxDisplayNameLength = 200;
    public const int MaxPasswordLength = 256;

    private const int RefreshTokenBytes = 32;

    /// <summary>Upper-invariant, trimmed: the form used for uniqueness and look-ups.</summary>
    public static string Normalize(string value) => value.Trim().ToUpperInvariant();

    public static string ValidateUserName(string? userName)
    {
        var trimmed = userName?.Trim() ?? string.Empty;
        if (trimmed.Length is < 3 or > MaxUserNameLength || !UserNamePattern().IsMatch(trimmed))
        {
            throw new IdentityException(
                IdentityError.InvalidUserName,
                $"The user name must be 3–{MaxUserNameLength} characters: letters, digits and . _ - @.");
        }

        return trimmed;
    }

    public static string ValidateEmail(string? email)
    {
        var trimmed = email?.Trim() ?? string.Empty;
        if (trimmed.Length > MaxEmailLength || !EmailPattern().IsMatch(trimmed))
        {
            throw new IdentityException(IdentityError.InvalidEmail, "The e-mail address is not valid.");
        }

        return trimmed;
    }

    public static string ValidateDisplayName(string? displayName, string fallback)
    {
        var trimmed = string.IsNullOrWhiteSpace(displayName) ? fallback : displayName.Trim();
        if (trimmed.Length > MaxDisplayNameLength)
        {
            throw new IdentityException(
                IdentityError.InvalidDisplayName, $"The display name must be at most {MaxDisplayNameLength} characters.");
        }

        return trimmed;
    }

    /// <summary>Length-based policy (NIST SP 800-63B style): long passwords, no composition rules, not the user name.</summary>
    public static void ValidatePassword(string? password, string userName, int minimumLength)
    {
        if (password is null || password.Length < minimumLength || password.Length > MaxPasswordLength
            || string.IsNullOrWhiteSpace(password)
            || string.Equals(password.Trim(), userName, StringComparison.OrdinalIgnoreCase))
        {
            throw new IdentityException(
                IdentityError.WeakPassword,
                $"The password must be {minimumLength}–{MaxPasswordLength} characters long and must not be the user name.");
        }
    }

    /// <summary>A new random refresh token (256 bits, URL-safe).</summary>
    public static string NewRefreshToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RefreshTokenBytes));

    /// <summary>Lower-case hex SHA-256: the only form of a refresh token that is stored.</summary>
    public static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static UserSummary ToSummary(UserAccount user, DateTimeOffset now) => new(
        user.Id,
        user.UserName,
        user.Email,
        user.DisplayName,
        user.IsActive,
        user.IsLockedOut(now),
        user.Roles,
        Permissions.ForRoles(user.Roles),
        user.CreatedAt,
        user.UpdatedAt,
        user.Version);

    [GeneratedRegex(@"^[A-Za-z0-9._\-@]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex UserNamePattern();

    // Deliberately simple: one @, no whitespace, a dot in the domain. Deliverability is not checked.
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex EmailPattern();
}
