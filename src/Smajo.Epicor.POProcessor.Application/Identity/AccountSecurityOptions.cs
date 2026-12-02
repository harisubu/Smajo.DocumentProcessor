namespace Smajo.Epicor.POProcessor.Application.Identity;

/// <summary>Account and session settings (section <c>Authentication</c>).</summary>
public sealed class AccountSecurityOptions
{
    public const string SectionName = "Authentication";

    /// <summary>Access-token lifetime. Role changes and deactivation take effect at the latest after this time.</summary>
    public int AccessTokenLifetimeMinutes { get; set; } = 15;

    /// <summary>Refresh-token lifetime; every refresh issues a new token (rotation).</summary>
    public int RefreshTokenLifetimeDays { get; set; } = 14;

    /// <summary>Failed logins before the account is locked.</summary>
    public int MaxFailedLoginAttempts { get; set; } = 5;

    public int LockoutMinutes { get; set; } = 15;

    /// <summary>Allows self-registration (as Viewer). Disable to let only administrators create accounts.</summary>
    public bool AllowSelfRegistration { get; set; } = true;

    public int MinimumPasswordLength { get; set; } = 12;

    /// <summary>Optional first Administrator, created at startup when no active Administrator exists.</summary>
    public BootstrapAdministratorOptions BootstrapAdministrator { get; set; } = new();
}

/// <summary>
/// The first Administrator account. Supply it through secrets or environment variables
/// (<c>Authentication__BootstrapAdministrator__Password</c>), never in a committed file.
/// </summary>
public sealed class BootstrapAdministratorOptions
{
    public string? UserName { get; set; }

    public string? Email { get; set; }

    public string? DisplayName { get; set; }

    public string? Password { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(UserName) && !string.IsNullOrWhiteSpace(Password);
}
