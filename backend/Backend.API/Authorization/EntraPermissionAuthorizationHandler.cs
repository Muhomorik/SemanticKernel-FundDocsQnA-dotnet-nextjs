using Microsoft.AspNetCore.Authorization;

namespace Backend.API.Authorization;

/// <summary>
/// Grants a <see cref="EntraPermissionRequirement"/> for two kinds of Entra tokens:
/// <list type="bullet">
/// <item>User token (desktop apps): the user holds the role <b>and</b> the calling app was granted the scope.</item>
/// <item>App-only token (background jobs): the app identity holds the role.</item>
/// </list>
/// A token that is neither (no <c>scp</c> and no <c>idtyp=app</c>) is rejected.
/// Values are compared case-sensitively, exactly as defined on the app registration.
/// </summary>
public sealed class EntraPermissionAuthorizationHandler : AuthorizationHandler<EntraPermissionRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        EntraPermissionRequirement requirement)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            return Task.CompletedTask;
        }

        var hasRole = EntraClaims.GetRoles(user).Contains(requirement.Role, StringComparer.Ordinal);
        if (!hasRole)
        {
            return Task.CompletedTask;
        }

        var scopes = EntraClaims.GetScopes(user);
        var allowed = scopes.Count > 0
            ? scopes.Contains(requirement.Scope, StringComparer.Ordinal)
            : EntraClaims.IsAppOnly(user);

        if (allowed)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
