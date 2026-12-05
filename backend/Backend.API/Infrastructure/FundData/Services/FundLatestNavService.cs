using Backend.API.ApplicationCore.DTOs.FundLatestNav;
using Backend.API.ApplicationCore.Services;

using Microsoft.EntityFrameworkCore;

namespace Backend.API.Infrastructure.FundData.Services;

/// <summary>
/// Reads the latest NAV date per fund from <see cref="FundDataDbContext"/> (read-only, no-tracking).
/// </summary>
public sealed class FundLatestNavService : IFundLatestNavService
{
    private readonly IDbContextFactory<FundDataDbContext> _contextFactory;

    public FundLatestNavService(IDbContextFactory<FundDataDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FundLatestNavDto>> GetLatestNavDatesAsync(
        string? company, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var query = context.FundProfiles
            .AsNoTracking()
            .Where(fp => fp.HistoryRecords.Any(h => h.NavDate != null));

        if (!string.IsNullOrWhiteSpace(company))
        {
            // ToLower on both sides: case-insensitive on SQL Server whatever the collation,
            // and on the InMemory provider used in tests.
            var companyLower = company.ToLower();
            query = query.Where(fp => fp.CompanyName != null && fp.CompanyName.ToLower() == companyLower);
        }

        var rows = await query
            .Select(fp => new
            {
                fp.Id,
                fp.Name,
                fp.CompanyName,
                NavDate = fp.HistoryRecords.Max(h => h.NavDate)
            })
            .ToListAsync(cancellationToken);

        // Sort after materializing: IsinId is a value-converted struct, ordering by its string is simplest here.
        return rows
            .Select(r => new FundLatestNavDto(
                r.Id.Isin,
                r.Name ?? string.Empty,
                r.CompanyName ?? string.Empty,
                r.NavDate!.Value))
            .OrderBy(f => f.Isin, StringComparer.Ordinal)
            .ToList();
    }
}
