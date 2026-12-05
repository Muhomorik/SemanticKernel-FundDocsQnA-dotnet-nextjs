using Backend.API.Domain.FundData.Models;
using Backend.API.Domain.FundData.ValueObjects;
using Backend.API.Infrastructure.FundData;
using Backend.API.Infrastructure.FundData.Services;

using Backend.Tests.TestInfrastructure;

using Microsoft.EntityFrameworkCore;

namespace Backend.Tests.Infrastructure.FundData;

[TestFixture]
[Category("Unit")]
[Category("FundData.Database")]
public class FundLatestNavService_GetLatestNavDatesAsyncTests
{
    private const string IsinA = "SE0000000001";
    private const string IsinB = "SE0000000002";
    private const string IsinC = "SE0000000003";

    private string _dbName = null!;
    private FundLatestNavService _sut = null!;

    [SetUp]
    public void SetUp()
    {
        _dbName = Guid.NewGuid().ToString();
        _sut = new FundLatestNavService(new InMemoryDbContextFactory(_dbName));
    }

    [Test]
    public async Task GetLatestNavDatesAsync_NoData_ReturnsEmptyList()
    {
        var result = await _sut.GetLatestNavDatesAsync(company: null);

        Assert.That(result, Is.Empty);
    }

    [Test]
    public async Task GetLatestNavDatesAsync_MultipleFunds_ReturnsMaxNavDatePerFund()
    {
        await SeedFund(IsinB, "Example Bond Fund", "AcmeCo",
            new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 25));
        await SeedFund(IsinA, "Example Index Fund", "Example Asset Mgmt",
            new DateOnly(2026, 12, 1), new DateOnly(2026, 11, 30));

        var result = await _sut.GetLatestNavDatesAsync(company: null);

        Assert.That(result, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(result[0].Isin, Is.EqualTo(IsinA));
            Assert.That(result[0].Name, Is.EqualTo("Example Index Fund"));
            Assert.That(result[0].CompanyName, Is.EqualTo("Example Asset Mgmt"));
            Assert.That(result[0].NavDate, Is.EqualTo(new DateOnly(2026, 12, 1)));
            Assert.That(result[1].Isin, Is.EqualTo(IsinB));
            Assert.That(result[1].NavDate, Is.EqualTo(new DateOnly(2026, 11, 27)));
        });
    }

    [Test]
    public async Task GetLatestNavDatesAsync_FundWithoutHistoryRecords_IsExcluded()
    {
        await SeedFund(IsinA, "Example Index Fund", "AcmeCo", new DateOnly(2026, 12, 1));
        await SeedFund(IsinB, "No History Fund", "AcmeCo");

        var result = await _sut.GetLatestNavDatesAsync(company: null);

        Assert.That(result.Select(f => f.Isin), Is.EqualTo(new[] { IsinA }));
    }

    [Test]
    public async Task GetLatestNavDatesAsync_FundWithOnlyNullNavDates_IsExcluded()
    {
        await SeedFund(IsinA, "Example Index Fund", "AcmeCo", new DateOnly(2026, 12, 1));
        await SeedFund(IsinB, "Null Dates Fund", "AcmeCo", navDates: [null, null]);

        var result = await _sut.GetLatestNavDatesAsync(company: null);

        Assert.That(result.Select(f => f.Isin), Is.EqualTo(new[] { IsinA }));
    }

    [Test]
    public async Task GetLatestNavDatesAsync_NullAndRealNavDates_IgnoresNulls()
    {
        await SeedFund(IsinA, "Example Index Fund", "AcmeCo",
            navDates: [null, new DateOnly(2026, 11, 27), null]);

        var result = await _sut.GetLatestNavDatesAsync(company: null);

        Assert.That(result.Single().NavDate, Is.EqualTo(new DateOnly(2026, 11, 27)));
    }

    [Test]
    public async Task GetLatestNavDatesAsync_CompanyFilter_ReturnsOnlyMatchingCompany()
    {
        await SeedFund(IsinA, "Example Index Fund", "AcmeCo", new DateOnly(2026, 12, 1));
        await SeedFund(IsinB, "Example Bond Fund", "Example Asset Mgmt", new DateOnly(2026, 12, 1));
        await SeedFund(IsinC, "Example Mixed Fund", "AcmeCo Global", new DateOnly(2026, 12, 1));

        var result = await _sut.GetLatestNavDatesAsync(company: "AcmeCo");

        Assert.That(result.Select(f => f.Isin), Is.EqualTo(new[] { IsinA }));
    }

    [TestCase("acmeco")]
    [TestCase("ACMECO")]
    [TestCase("AcMeCo")]
    public async Task GetLatestNavDatesAsync_CompanyFilter_IsCaseInsensitive(string company)
    {
        await SeedFund(IsinA, "Example Index Fund", "AcmeCo", new DateOnly(2026, 12, 1));
        await SeedFund(IsinB, "Example Bond Fund", "Example Asset Mgmt", new DateOnly(2026, 12, 1));

        var result = await _sut.GetLatestNavDatesAsync(company);

        Assert.That(result.Select(f => f.Isin), Is.EqualTo(new[] { IsinA }));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public async Task GetLatestNavDatesAsync_EmptyCompanyFilter_ReturnsAllFunds(string? company)
    {
        await SeedFund(IsinA, "Example Index Fund", "AcmeCo", new DateOnly(2026, 12, 1));
        await SeedFund(IsinB, "Example Bond Fund", "Example Asset Mgmt", new DateOnly(2026, 12, 1));

        var result = await _sut.GetLatestNavDatesAsync(company);

        Assert.That(result, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task GetLatestNavDatesAsync_CompanyFilter_SkipsFundsWithNullCompany()
    {
        await SeedFund(IsinA, "Example Index Fund", "AcmeCo", new DateOnly(2026, 12, 1));
        await SeedFund(IsinB, "No Company Fund", companyName: null, new DateOnly(2026, 12, 1));

        var result = await _sut.GetLatestNavDatesAsync(company: "AcmeCo");

        Assert.That(result.Select(f => f.Isin), Is.EqualTo(new[] { IsinA }));
    }

    [Test]
    public async Task GetLatestNavDatesAsync_NullCompanyName_MapsToEmptyString()
    {
        await SeedFund(IsinA, "Example Index Fund", companyName: null, new DateOnly(2026, 12, 1));

        var result = await _sut.GetLatestNavDatesAsync(company: null);

        Assert.That(result.Single().CompanyName, Is.EqualTo(string.Empty));
    }

    private Task SeedFund(string isin, string name, string? companyName, params DateOnly[] navDates) =>
        SeedFund(isin, name, companyName, navDates.Select(d => (DateOnly?)d).ToArray());

    private async Task SeedFund(string isin, string name, string? companyName, DateOnly?[] navDates)
    {
        await using var context = InMemoryFundDataDbContextFactory.Create(_dbName);

        var isinId = IsinId.Create(isin);
        context.FundProfiles.Add(new FundProfile
        {
            Id = isinId,
            Name = name,
            CompanyName = companyName,
            FirstSeenAt = DateTimeOffset.UtcNow,
        });

        foreach (var navDate in navDates)
        {
            context.FundHistoryRecords.Add(new FundHistoryRecord
            {
                IsinId = isinId,
                NavDate = navDate,
                Nav = 100m,
            });
        }

        await context.SaveChangesAsync();
    }

    /// <summary>
    /// IDbContextFactory that creates InMemory contexts with a shared database name.
    /// </summary>
    private sealed class InMemoryDbContextFactory(string dbName) : IDbContextFactory<FundDataDbContext>
    {
        public FundDataDbContext CreateDbContext() => InMemoryFundDataDbContextFactory.Create(dbName);
    }
}
