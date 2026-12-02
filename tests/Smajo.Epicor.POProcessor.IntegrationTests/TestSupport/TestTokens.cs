using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Smajo.Epicor.POProcessor.IntegrationTests.TestSupport;

/// <summary>Mints access tokens for tests with the test-only signing key configured by <see cref="ApiFactory"/>.</summary>
internal static class TestTokens
{
    /// <summary>Test-only value (never used outside the in-memory test host).</summary>
    public const string SigningKey = "integration-tests-only-signing-key-0123456789abcdef";

    public static string Create(Guid userId, params string[] roles) => Create(userId, roles, DateTime.UtcNow.AddMinutes(15));

    public static string Create(Guid userId, string[] roles, DateTime expires, string? signingKey = null) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "Smajo.Epicor.POProcessor",
            Audience = "Smajo.Epicor.POProcessor.Api",
            IssuedAt = expires.AddMinutes(-30),
            NotBefore = expires.AddMinutes(-30),
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey ?? SigningKey)), SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = userId.ToString(),
                ["name"] = "synthetic-user",
                ["role"] = roles,
            },
        });
}
