using Backend.API.ApplicationCore.DTOs;
using Backend.API.Authorization;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.API.Controllers;

/// <summary>
/// Test endpoint for the Microsoft Entra ID setup: returns who the backend thinks is calling.
/// </summary>
[ApiController]
[Route("api/entra")]
[EnableRateLimiting("ApiRateLimit")]
public class EntraAuthController : ControllerBase
{
    /// <summary>
    /// Returns the caller's identity, roles and scopes. Requires the <c>Funds.Read</c> role (and, for user tokens, the <c>Funds.Read.Delegated</c> scope).
    /// </summary>
    [HttpGet("whoami")]
    [Authorize(Policy = EntraPolicies.FundsRead)]
    [ProducesResponseType<EntraWhoAmIResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<EntraWhoAmIResponse> WhoAmI()
    {
        var isApp = EntraClaims.IsAppOnly(User);

        return new EntraWhoAmIResponse(
            CallerType: isApp ? "app" : "user",
            ObjectId: User.FindFirst(EntraClaims.ObjectId)?.Value,
            ClientAppId: User.FindFirst(EntraClaims.ClientAppId)?.Value,
            UserName: isApp ? null : User.FindFirst(EntraClaims.PreferredUserName)?.Value,
            Roles: EntraClaims.GetRoles(User),
            Scopes: EntraClaims.GetScopes(User));
    }
}
