using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Smajo.Epicor.POProcessor.Application.Identity;

namespace Smajo.Epicor.POProcessor.API.Security;

/// <summary>JWT settings (section <c>Authentication:Jwt</c>).</summary>
public sealed class JwtOptions
{
    public const string SectionName = "Authentication:Jwt";

    /// <summary>Minimum signing-key length for HMAC-SHA256 (256 bits).</summary>
    public const int MinimumKeyBytes = 32;

    public string Issuer { get; set; } = "Smajo.Epicor.POProcessor";

    public string Audience { get; set; } = "Smajo.Epicor.POProcessor.Api";

    /// <summary>
    /// HMAC-SHA256 signing key, at least 32 bytes (UTF-8). Required outside Development; supply it through a secret
    /// (<c>Authentication__Jwt__SigningKey</c>), never in a committed file. Without it, Development uses a random key
    /// per process (tokens become invalid on restart).
    /// </summary>
    public string? SigningKey { get; set; }
}

/// <summary>Claim names used in access tokens (not mapped to legacy WS-* claim types).</summary>
internal static class TokenClaims
{
    public const string Subject = JwtRegisteredClaimNames.Sub;
    public const string Name = "name";
    public const string Role = "role";
    public const string SecurityStamp = "sstamp";
}

/// <summary>The process-wide signing key, resolved once at startup.</summary>
internal sealed class JwtSigningKey
{
    public JwtSigningKey(SecurityKey key, bool isEphemeral)
    {
        Key = key;
        IsEphemeral = isEphemeral;
    }

    public SecurityKey Key { get; }

    /// <summary>True when Development generated a random key because none was configured.</summary>
    public bool IsEphemeral { get; }

    public static JwtSigningKey Create(JwtOptions options, bool isDevelopment)
    {
        if (string.IsNullOrWhiteSpace(options.SigningKey))
        {
            if (!isDevelopment)
            {
                throw new InvalidOperationException(
                    "Authentication:Jwt:SigningKey is not configured. Set the secret 'Authentication__Jwt__SigningKey' " +
                    $"to a random value of at least {JwtOptions.MinimumKeyBytes} bytes.");
            }

            return new JwtSigningKey(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(64)), isEphemeral: true);
        }

        var bytes = Encoding.UTF8.GetBytes(options.SigningKey);
        if (bytes.Length < JwtOptions.MinimumKeyBytes)
        {
            throw new InvalidOperationException($"Authentication:Jwt:SigningKey must be at least {JwtOptions.MinimumKeyBytes} bytes long.");
        }

        return new JwtSigningKey(new SymmetricSecurityKey(bytes), isEphemeral: false);
    }
}

/// <summary>Issues HMAC-SHA256 signed JWT access tokens.</summary>
internal sealed class JwtAccessTokenIssuer : IAccessTokenIssuer
{
    private readonly JsonWebTokenHandler _handler = new();
    private readonly JwtOptions _options;
    private readonly SigningCredentials _credentials;

    public JwtAccessTokenIssuer(IOptions<JwtOptions> options, JwtSigningKey signingKey)
    {
        _options = options.Value;
        _credentials = new SigningCredentials(signingKey.Key, SecurityAlgorithms.HmacSha256);
    }

    public AccessToken Issue(UserAccount user, DateTimeOffset issuedAt, TimeSpan lifetime)
    {
        var expiresAt = issuedAt + lifetime;
        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            IssuedAt = issuedAt.UtcDateTime,
            NotBefore = issuedAt.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = _credentials,
            Claims = new Dictionary<string, object>
            {
                [TokenClaims.Subject] = user.Id.ToString(),
                [TokenClaims.Name] = user.UserName,
                [TokenClaims.Role] = user.Roles.ToArray(),
                [TokenClaims.SecurityStamp] = user.SecurityStamp.ToString("N"),
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            },
        });
        return new AccessToken(token, expiresAt);
    }
}
