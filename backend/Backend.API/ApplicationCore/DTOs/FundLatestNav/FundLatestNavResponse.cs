namespace Backend.API.ApplicationCore.DTOs.FundLatestNav;

/// <summary>
/// Response for <c>GET /api/fund-nav/latest</c>.
/// </summary>
/// <param name="ReadAt">When the server read the data (UTC; serialized with a <c>Z</c> suffix).</param>
/// <param name="Funds">Every fund with at least one NAV date. Possibly empty, never null.</param>
public record FundLatestNavResponse(DateTime ReadAt, IReadOnlyList<FundLatestNavDto> Funds);
