using Backend.API.Configuration;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace Backend.API.Authorization;

/// <summary>
/// Registers Microsoft Entra ID token validation and the permission policies.
/// Additive only: endpoints without <c>[Authorize]</c> and the API key middleware are not affected.
/// </summary>
public static class EntraAuthenticationExtensions
{
    public static IServiceCollection AddEntraAuthentication(
        this IServiceCollection services,
        EntraOptions options)
    {
        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(jwt =>
            {
                // Keep short JWT claim names (roles, scp, oid, azp, idtyp) instead of mapping them to URIs
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.RoleClaimType = EntraClaims.Roles;
                jwt.TokenValidationParameters.NameClaimType = EntraClaims.PreferredUserName;

                if (!options.IsEnabled)
                {
                    // No issuer, audience or signing keys: every token fails validation (401)
                    return;
                }

                // Signing keys come from the tenant's OpenID metadata, downloaded once and cached
                jwt.Authority = options.Issuer;
                jwt.TokenValidationParameters.ValidIssuer = options.Issuer;
                jwt.TokenValidationParameters.ValidAudiences = options.Audiences;
            });

        services.AddSingleton<IAuthorizationHandler, EntraPermissionAuthorizationHandler>();

        services.AddAuthorizationBuilder()
            .AddPolicy(EntraPolicies.FundsRead, policy => policy
                .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .AddRequirements(new EntraPermissionRequirement(EntraPermissions.FundsReadRole, EntraPermissions.FundsReadScope)));

        return services;
    }
}
