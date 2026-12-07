namespace Backend.API.ApplicationCore.DTOs;

/// <summary>
/// Caller identity as seen by the backend (from <c>GET /api/entra/whoami</c>), for testing Entra setup.
/// </summary>
/// <param name="CallerType"><c>user</c> (desktop app on behalf of a user) or <c>app</c> (app-only token).</param>
/// <param name="ObjectId">The <c>oid</c> claim: the user or the app identity.</param>
/// <param name="ClientAppId">The <c>azp</c> claim: the app that requested the token.</param>
/// <param name="UserName">The <c>preferred_username</c> claim; null for app-only tokens.</param>
/// <param name="Roles">App roles from the <c>roles</c> claim.</param>
/// <param name="Scopes">Delegated scopes from the <c>scp</c> claim; empty for app-only tokens.</param>
public sealed record EntraWhoAmIResponse(
    string CallerType,
    string? ObjectId,
    string? ClientAppId,
    string? UserName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Scopes);
