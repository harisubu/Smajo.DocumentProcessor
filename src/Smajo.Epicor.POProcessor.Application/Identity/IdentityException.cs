namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>Reasons an identity operation is refused. The API maps each to an HTTP status.</summary>
public enum IdentityError
{
    /// <summary>Wrong user name or password, unknown, locked or inactive account (one generic answer, 401).</summary>
    InvalidCredentials = 1,

    /// <summary>The refresh token is missing, unknown, expired, revoked or was reused (401).</summary>
    InvalidRefreshToken = 2,

    /// <summary>Self-registration is disabled (403).</summary>
    RegistrationDisabled = 3,

    /// <summary>The user name or e-mail address is already in use (409).</summary>
    AccountAlreadyExists = 4,

    /// <summary>The user name does not meet the rules (400).</summary>
    InvalidUserName = 5,

    /// <summary>The e-mail address is not valid (400).</summary>
    InvalidEmail = 6,

    /// <summary>The display name is empty or too long (400).</summary>
    InvalidDisplayName = 7,

    /// <summary>The password does not meet the policy (400).</summary>
    WeakPassword = 8,

    /// <summary>An unknown role name was supplied (400).</summary>
    UnknownRole = 9,

    /// <summary>The operation would leave no active Administrator (409).</summary>
    LastAdministrator = 10,

    /// <summary>The current password is wrong (400, the caller is authenticated).</summary>
    CurrentPasswordIncorrect = 11,
}

/// <summary>An identity operation was refused. The message is safe to show to API consumers.</summary>
public sealed class IdentityException : Exception
{
    public IdentityException(IdentityError error, string message)
        : base(message)
    {
        Error = error;
    }

    public IdentityError Error { get; }

    internal static IdentityException InvalidCredentials() =>
        new(IdentityError.InvalidCredentials, "The user name or password is incorrect, or the account is locked or inactive.");

    internal static IdentityException InvalidRefreshToken() =>
        new(IdentityError.InvalidRefreshToken, "The session has expired. Please sign in again.");
}
