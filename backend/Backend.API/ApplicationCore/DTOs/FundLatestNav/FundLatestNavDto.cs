namespace Backend.API.ApplicationCore.DTOs.FundLatestNav;

/// <summary>
/// The latest NAV date of one fund, as returned by <c>GET /api/fund-nav/latest</c>.
/// </summary>
/// <param name="Isin">Fund ISIN (<c>FundProfiles.Isin</c>).</param>
/// <param name="Name">Fund name; empty string if unknown.</param>
/// <param name="CompanyName">Fund management company; empty string if unknown.</param>
/// <param name="NavDate">Latest <c>FundHistoryRecords.NavDate</c> for the fund (serialized as <c>yyyy-MM-dd</c>).</param>
public record FundLatestNavDto(string Isin, string Name, string CompanyName, DateOnly NavDate);
