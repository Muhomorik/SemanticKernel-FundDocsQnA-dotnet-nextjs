using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;

using Backend.API.ApplicationCore.DTOs;
using Backend.API.ApplicationCore.DTOs.FundLatestNav;
using Backend.API.ApplicationCore.Services;
using Backend.API.Authorization;
using Backend.API.Configuration;
using Backend.API.Controllers;
using Backend.Tests.TestInfrastructure;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

using Moq;

namespace Backend.Tests.Authorization;

/// <summary>
/// Runs the real Entra authentication setup and <see cref="EntraAuthController"/> in an in-memory server.
/// Tokens are signed with a test key instead of Entra's keys; everything else is production code.
/// </summary>
[TestFixture]
[Category("Integration")]
[Category("Auth")]
public class EntraAuthenticationPipelineTests
{
    private const string TenantId = "00000000-0000-0000-0000-00000000000a";
    private const string ClientId = "00000000-0000-0000-0000-00000000000b";
    private const string WhoAmIPath = "/api/entra/whoami";
    private const string FundNavLatestPath = "/api/fund-nav/latest";
    private const string PublicPath = "/public";

    private static readonly string Issuer = $"https://login.microsoftonline.com/{TenantId}/v2.0";

    private TestEntraTokenFactory _tokens = null!;
    private WebApplication? _app;
    private HttpClient? _client;

    [SetUp]
    public void SetUp() => _tokens = new TestEntraTokenFactory();

    [TearDown]
    public async Task TearDown()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    private async Task<HttpClient> StartServerAsync(string tenantId = TenantId, string clientId = ClientId)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        builder.Services
            .AddControllers()
            .AddApplicationPart(typeof(EntraAuthController).Assembly);
        builder.Services.AddEntraAuthentication(new EntraOptions { TenantId = tenantId, ClientId = clientId });

        // Dependencies of FundNavController (the data itself is covered by its own tests)
        builder.Services.AddSingleton(new BackendOptions
        {
            EmbeddingsFilePath = "test.json",
            OpenAIApiKey = "test-key",
            OpenAIEmbeddingModel = "text-embedding-3-small",
            MemoryCollectionName = "test",
            AzureSqlConnectionString = "Server=test;Database=test;"
        });
        var latestNav = new Mock<IFundLatestNavService>();
        latestNav
            .Setup(s => s.GetLatestNavDatesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new FundLatestNavDto("SE0000000001", "Example Index Fund", "AcmeCo", new DateOnly(2026, 11, 27))]);
        builder.Services.AddSingleton(latestNav.Object);

        // Replace Entra's published signing keys with the test key; validation rules stay as configured.
        // Configure (not PostConfigure): runs before JwtBearer's own post-configure step, which then
        // uses this static configuration instead of downloading keys from login.microsoftonline.com.
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
        {
            o.Configuration = new OpenIdConnectConfiguration();
            o.Configuration.SigningKeys.Add(_tokens.SigningKey);
        });

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        _app.MapGet(PublicPath, () => "ok");

        await _app.StartAsync();
        _client = _app.GetTestClient();
        return _client;
    }

    private static async Task<HttpResponseMessage> GetAsync(
        HttpClient client, string path, string scheme, string value)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue(scheme, value);
        return await client.SendAsync(request);
    }

    private string UserToken(string[] roles, string scopes, string audience = ClientId) =>
        _tokens.Create(Issuer, audience, TestEntraTokenFactory.UserClaims(roles, scopes));

    // ─── Accepted ────────────────────────────────────────────────────────────

    [Test]
    public async Task WhoAmI_UserTokenWithRoleAndScope_Returns200WithIdentity()
    {
        // Arrange
        var client = await StartServerAsync();
        var token = UserToken(["Funds.Read"], "Funds.Read.Delegated");

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await response.Content.ReadFromJsonAsync<EntraWhoAmIResponse>();
        Assert.Multiple(() =>
        {
            Assert.That(body!.CallerType, Is.EqualTo("user"));
            Assert.That(body.ObjectId, Is.EqualTo("user-object-id"));
            Assert.That(body.ClientAppId, Is.EqualTo("desktop-client-id"));
            Assert.That(body.Roles, Is.EqualTo(new[] { "Funds.Read" }));
            Assert.That(body.Scopes, Is.EqualTo(new[] { "Funds.Read.Delegated" }));
        });
    }

    [Test]
    public async Task WhoAmI_AppTokenWithRole_Returns200()
    {
        // Arrange
        var client = await StartServerAsync();
        var token = _tokens.Create(Issuer, ClientId, TestEntraTokenFactory.AppClaims(["Funds.Read"]));

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task WhoAmI_AudienceIsApplicationIdUri_Returns200()
    {
        // Arrange
        var client = await StartServerAsync();
        var token = UserToken(["Funds.Read"], "Funds.Read.Delegated", audience: $"api://{ClientId}");

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    // ─── 403: valid token, missing permission ────────────────────────────────

    [Test]
    public async Task WhoAmI_UserTokenWithRoleButNoScope_Returns403()
    {
        // Arrange
        var client = await StartServerAsync();
        var token = UserToken(["Funds.Read"], "Funds.Write.Delegated");

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task WhoAmI_UserTokenWithoutRole_Returns403()
    {
        // Arrange
        var client = await StartServerAsync();
        var token = UserToken([], "Funds.Read.Delegated");

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    // ─── 401: no valid token ─────────────────────────────────────────────────

    [Test]
    public async Task WhoAmI_NoToken_Returns401()
    {
        // Arrange
        var client = await StartServerAsync();

        // Act
        using var response = await client.GetAsync(WhoAmIPath);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task WhoAmI_TokenForOtherApi_Returns401()
    {
        // Arrange
        var client = await StartServerAsync();
        var token = UserToken(["Funds.Read"], "Funds.Read.Delegated", audience: "some-other-api");

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task WhoAmI_TokenFromOtherTenant_Returns401()
    {
        // Arrange
        var client = await StartServerAsync();
        var otherIssuer = "https://login.microsoftonline.com/00000000-0000-0000-0000-0000000000ff/v2.0";
        var token = _tokens.Create(otherIssuer, ClientId, TestEntraTokenFactory.UserClaims(["Funds.Read"], "Funds.Read.Delegated"));

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task WhoAmI_ExpiredToken_Returns401()
    {
        // Arrange
        var client = await StartServerAsync();
        var token = _tokens.Create(Issuer, ClientId, TestEntraTokenFactory.UserClaims(["Funds.Read"], "Funds.Read.Delegated"),
            expiresUtc: DateTime.UtcNow.AddMinutes(-10));

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task WhoAmI_TokenSignedWithUnknownKey_Returns401()
    {
        // Arrange
        var client = await StartServerAsync();
        var forgedKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var token = _tokens.Create(Issuer, ClientId, TestEntraTokenFactory.UserClaims(["Funds.Read"], "Funds.Read.Delegated"),
            signingKey: forgedKey);

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task WhoAmI_ApiKeyHeader_Returns401()
    {
        // Arrange
        var client = await StartServerAsync();

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "ApiKey", "some-api-key");

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task WhoAmI_EntraNotConfigured_Returns401()
    {
        // Arrange
        var client = await StartServerAsync(tenantId: "", clientId: "");
        var token = UserToken(["Funds.Read"], "Funds.Read.Delegated");

        // Act
        using var response = await GetAsync(client, WhoAmIPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    // ─── Endpoints without [Authorize] are unaffected ────────────────────────

    [Test]
    public async Task PublicEndpoint_InvalidBearerToken_Returns200()
    {
        // Arrange
        var client = await StartServerAsync();

        // Act
        using var response = await GetAsync(client, PublicPath, "Bearer", "not-a-jwt");

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    // ─── GET /api/fund-nav/latest ────────────────────────────────────────────

    [Test]
    public async Task FundNavLatest_NoToken_Returns401()
    {
        // Arrange
        var client = await StartServerAsync();

        // Act
        using var response = await client.GetAsync(FundNavLatestPath);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task FundNavLatest_AppTokenWithoutRole_Returns403()
    {
        // Arrange
        var client = await StartServerAsync();
        var token = _tokens.Create(Issuer, ClientId, TestEntraTokenFactory.AppClaims([]));

        // Act
        using var response = await GetAsync(client, FundNavLatestPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task FundNavLatest_AppTokenWithRole_Returns200WithContractJson()
    {
        // Arrange: managed identity of a background job, as FikaFinans calls it
        var client = await StartServerAsync();
        var token = _tokens.Create(Issuer, ClientId, TestEntraTokenFactory.AppClaims(["Funds.Read"]));

        // Act
        using var response = await GetAsync(client, FundNavLatestPath, "Bearer", token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var fund = root.GetProperty("funds")[0];
        Assert.Multiple(() =>
        {
            Assert.That(root.GetProperty("readAt").GetString(), Does.EndWith("Z"));
            Assert.That(fund.GetProperty("isin").GetString(), Is.EqualTo("SE0000000001"));
            Assert.That(fund.GetProperty("name").GetString(), Is.EqualTo("Example Index Fund"));
            Assert.That(fund.GetProperty("companyName").GetString(), Is.EqualTo("AcmeCo"));
            Assert.That(fund.GetProperty("navDate").GetString(), Is.EqualTo("2026-11-27"));
        });
    }
}
