using System.Security.Claims;

namespace Backend.API.Authorization;

/// <summary>
/// Reads Microsoft Entra access token claims. Requires <c>MapInboundClaims = false</c>,
/// so claims keep their short JWT names.
/// </summary>
public static class EntraClaims
{
    public const string Roles = "roles";
    public const string Scope = "scp";
    public const string TokenType = "idtyp";
    public const string ObjectId = "oid";
    public const string ClientAppId = "azp";
    public const string PreferredUserName = "preferred_username";

    /// <summary>Value of <c>idtyp</c> in app-only tokens (emitted by default for those).</summary>
    public const string AppTokenType = "app";

    public static IReadOnlyList<string> GetRoles(ClaimsPrincipal principal) =>
        principal.FindAll(Roles).Select(c => c.Value).ToList();

    /// <summary>Delegated scopes; <c>scp</c> is a space-separated list and only present in user tokens.</summary>
    public static IReadOnlyList<string> GetScopes(ClaimsPrincipal principal) =>
        principal.FindAll(Scope)
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToList();

    /// <summary>True when the token is app-only (a background job or managed identity, no user).</summary>
    public static bool IsAppOnly(ClaimsPrincipal principal) =>
        principal.FindFirst(TokenType)?.Value == AppTokenType;
}
