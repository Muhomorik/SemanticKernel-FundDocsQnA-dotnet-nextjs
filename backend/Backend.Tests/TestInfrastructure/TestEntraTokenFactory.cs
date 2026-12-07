using System.Security.Cryptography;

using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Backend.Tests.TestInfrastructure;

/// <summary>
/// Creates signed JWTs that look like Microsoft Entra v2.0 access tokens, for auth pipeline tests.
/// Signed with a random symmetric test key instead of Entra's real keys.
/// </summary>
internal sealed class TestEntraTokenFactory
{
    public SymmetricSecurityKey SigningKey { get; } = new(RandomNumberGenerator.GetBytes(32));

    public string Create(
        string issuer,
        string audience,
        IDictionary<string, object> claims,
        DateTime? expiresUtc = null,
        SecurityKey? signingKey = null)
    {
        var expires = expiresUtc ?? DateTime.UtcNow.AddHours(1);

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = expires.AddHours(-1),
            NotBefore = expires.AddHours(-1),
            Expires = expires,
            SigningCredentials = new SigningCredentials(signingKey ?? SigningKey, SecurityAlgorithms.HmacSha256)
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    /// <summary>Claims of a delegated token: a desktop app calling on behalf of a signed-in user.</summary>
    public static Dictionary<string, object> UserClaims(string[] roles, string scopes) => new()
    {
        ["oid"] = "user-object-id",
        ["azp"] = "desktop-client-id",
        ["preferred_username"] = "user@example.com",
        ["roles"] = roles,
        ["scp"] = scopes
    };

    /// <summary>Claims of an app-only token: a background job or managed identity.</summary>
    public static Dictionary<string, object> AppClaims(string[] roles) => new()
    {
        ["oid"] = "app-object-id",
        ["azp"] = "job-client-id",
        ["idtyp"] = "app",
        ["roles"] = roles
    };
}
