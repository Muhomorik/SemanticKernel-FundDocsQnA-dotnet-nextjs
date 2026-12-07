using Microsoft.AspNetCore.Authorization;

namespace Backend.API.Authorization;

/// <summary>
/// Requires a Microsoft Entra ID permission, see <see cref="EntraPermissionAuthorizationHandler"/>.
/// </summary>
/// <param name="Role">App role the user or app identity must hold (<c>roles</c> claim).</param>
/// <param name="Scope">Delegated scope a desktop app must have been granted (<c>scp</c> claim); not used for app-only tokens.</param>
public sealed record EntraPermissionRequirement(string Role, string Scope) : IAuthorizationRequirement;
