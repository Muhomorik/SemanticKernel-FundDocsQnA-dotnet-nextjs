using Backend.API.ApplicationCore.DTOs.FundLatestNav;

namespace Backend.API.ApplicationCore.Services;

/// <summary>
/// Reads the latest NAV date per fund from the fund database.
/// </summary>
public interface IFundLatestNavService
{
    /// <summary>
    /// Returns every fund that has at least one history record with a NAV date,
    /// with its latest NAV date. Funds without a NAV date are left out.
    /// </summary>
    /// <param name="company">
    /// Optional company name, matched exactly but case-insensitively.
    /// Null, empty or whitespace returns all companies.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>One entry per fund, ordered by ISIN.</returns>
    Task<IReadOnlyList<FundLatestNavDto>> GetLatestNavDatesAsync(
        string? company, CancellationToken cancellationToken = default);
}
