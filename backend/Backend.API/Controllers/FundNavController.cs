using Backend.API.ApplicationCore.DTOs.FundLatestNav;
using Backend.API.ApplicationCore.Services;
using Backend.API.Authorization;
using Backend.API.Configuration;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.API.Controllers;

/// <summary>
/// Read-only NAV information per fund, for other apps (for example a pipeline that
/// re-processes funds whose NAV date moved). Protected by Microsoft Entra ID.
/// </summary>
/// <remarks>
/// Lives outside <c>/api/funds/*</c> on purpose: that prefix goes through
/// <c>ApiKeyAuthenticationMiddleware</c>, which would reject the Entra Bearer token.
/// Only available when AzureSqlConnectionString is configured.
/// </remarks>
[ApiController]
[Route("api/fund-nav")]
[EnableRateLimiting("ApiRateLimit")]
public class FundNavController : ControllerBase
{
    private readonly IFundLatestNavService _latestNavService;
    private readonly BackendOptions _options;
    private readonly ILogger<FundNavController> _logger;

    public FundNavController(
        IFundLatestNavService latestNavService,
        BackendOptions options,
        ILogger<FundNavController> logger)
    {
        _latestNavService = latestNavService;
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Returns the latest NAV date of every fund that has at least one NAV record.
    /// Requires the <c>Funds.Read</c> role (and, for user tokens, the <c>Funds.Read.Delegated</c> scope).
    /// </summary>
    /// <param name="company">
    /// Optional company name, exact match, case-insensitive. Missing or empty returns all companies.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <response code="200">Funds with their latest NAV date (<c>yyyy-MM-dd</c>); <c>funds</c> may be empty.</response>
    /// <response code="401">Missing or invalid Bearer token.</response>
    /// <response code="403">Valid token without the <c>Funds.Read</c> permission.</response>
    /// <response code="500">The data could not be read. No partial list is returned.</response>
    /// <response code="503">Azure SQL is not configured on this server.</response>
    [HttpGet("latest")]
    [Authorize(Policy = EntraPolicies.FundsRead)]
    [ProducesResponseType<FundLatestNavResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<FundLatestNavResponse>> GetLatest(
        [FromQuery] string? company,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.AzureSqlConnectionString))
        {
            _logger.LogWarning("Latest NAV request rejected: Azure SQL not configured");
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "Fund NAV data requires Azure SQL Database configuration" });
        }

        try
        {
            var readAt = DateTime.UtcNow;
            var funds = await _latestNavService.GetLatestNavDatesAsync(company, cancellationToken);
            return Ok(new FundLatestNavResponse(readAt, funds));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reading latest NAV dates (company filter: {Company})", company);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new { error = "An error occurred while reading latest NAV dates" });
        }
    }
}
