using System.Reflection;

using AutoFixture;
using AutoFixture.AutoMoq;

using Backend.API.ApplicationCore.DTOs.FundLatestNav;
using Backend.API.ApplicationCore.Services;
using Backend.API.Authorization;
using Backend.API.Configuration;
using Backend.API.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Moq;

namespace Backend.Tests.Controllers;

[TestFixture]
[Category("Unit")]
[Category("Controller")]
public class FundNavControllerTests
{
    private IFixture _fixture = null!;
    private Mock<IFundLatestNavService> _serviceMock = null!;

    [SetUp]
    public void SetUp()
    {
        _fixture = new Fixture().Customize(new AutoMoqCustomization());
        _serviceMock = _fixture.Freeze<Mock<IFundLatestNavService>>();
        _fixture.Inject(Options(azureSqlConnectionString: "Server=test;Database=test;"));
    }

    #region Helpers

    private static BackendOptions Options(string? azureSqlConnectionString) => new()
    {
        EmbeddingsFilePath = "test.json",
        OpenAIApiKey = "test-key",
        OpenAIEmbeddingModel = "text-embedding-3-small",
        MemoryCollectionName = "test",
        AzureSqlConnectionString = azureSqlConnectionString
    };

    private FundNavController CreateSut() =>
        _fixture.Build<FundNavController>().OmitAutoProperties().Create();

    private void SetupService(IReadOnlyList<FundLatestNavDto> funds) =>
        _serviceMock
            .Setup(s => s.GetLatestNavDatesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(funds);
    #endregion

    #region Success

    [Test]
    public async Task GetLatest_FundsFound_Returns200WithFundsAndReadAt()
    {
        // Arrange
        var funds = new List<FundLatestNavDto>
        {
            new("SE0000000001", "Example Index Fund", "AcmeCo", new DateOnly(2026, 11, 27)),
            new("SE0000000002", "Example Bond Fund", "Example Asset Mgmt", new DateOnly(2026, 11, 28)),
        };
        SetupService(funds);
        var sut = CreateSut();
        var before = DateTime.UtcNow;

        // Act
        var result = await sut.GetLatest(company: null, CancellationToken.None);

        // Assert
        var ok = result.Result as OkObjectResult;
        Assert.That(ok, Is.Not.Null);
        var body = (FundLatestNavResponse)ok!.Value!;
        Assert.Multiple(() =>
        {
            Assert.That(body.Funds, Is.EqualTo(funds));
            Assert.That(body.ReadAt.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(body.ReadAt, Is.InRange(before, DateTime.UtcNow));
        });
    }

    [Test]
    public async Task GetLatest_NoFunds_Returns200WithEmptyList()
    {
        // Arrange
        SetupService([]);
        var sut = CreateSut();

        // Act
        var result = await sut.GetLatest(company: null, CancellationToken.None);

        // Assert
        var body = (FundLatestNavResponse)((OkObjectResult)result.Result!).Value!;
        Assert.That(body.Funds, Is.Not.Null.And.Empty);
    }

    [Test]
    public async Task GetLatest_CompanyGiven_PassesCompanyToService()
    {
        // Arrange
        SetupService([]);
        var sut = CreateSut();

        // Act
        await sut.GetLatest(company: "AcmeCo", CancellationToken.None);

        // Assert
        _serviceMock.Verify(s => s.GetLatestNavDatesAsync("AcmeCo", It.IsAny<CancellationToken>()), Times.Once);
    }
    #endregion

    #region Errors

    [Test]
    public async Task GetLatest_SqlNotConfigured_Returns503()
    {
        // Arrange
        _fixture.Inject(Options(azureSqlConnectionString: null));
        var sut = CreateSut();

        // Act
        var result = await sut.GetLatest(company: null, CancellationToken.None);

        // Assert
        Assert.That(result.Result, Is.InstanceOf<ObjectResult>()
            .With.Property("StatusCode").EqualTo(StatusCodes.Status503ServiceUnavailable));
        _serviceMock.VerifyNoOtherCalls();
    }

    [Test]
    public async Task GetLatest_ServiceThrows_Returns500WithoutFunds()
    {
        // Arrange
        _serviceMock
            .Setup(s => s.GetLatestNavDatesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));
        var sut = CreateSut();

        // Act
        var result = await sut.GetLatest(company: null, CancellationToken.None);

        // Assert
        var error = result.Result as ObjectResult;
        Assert.That(error, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(error!.StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
            Assert.That(error.Value, Is.Not.InstanceOf<FundLatestNavResponse>());
        });
    }
    #endregion

    #region Auth wiring

    [Test]
    public void GetLatest_RequiresFundsReadPolicy()
    {
        // Arrange
        var method = typeof(FundNavController).GetMethod(nameof(FundNavController.GetLatest))!;

        // Act
        var authorize = method.GetCustomAttribute<AuthorizeAttribute>();

        // Assert
        Assert.That(authorize?.Policy, Is.EqualTo(EntraPolicies.FundsRead));
    }

    [Test]
    public void Controller_RouteIsOutsideApiKeyProtectedPaths()
    {
        // Arrange
        var route = typeof(FundNavController).GetCustomAttribute<RouteAttribute>()!.Template;

        // Assert: /api/funds/* and /api/embeddings/* go through ApiKeyAuthenticationMiddleware,
        // which would reject the Entra Bearer token before it reaches the policy.
        Assert.That(route, Is.EqualTo("api/fund-nav"));
    }

    #endregion
}
