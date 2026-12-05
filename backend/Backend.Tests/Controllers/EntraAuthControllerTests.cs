using System.Security.Claims;

using AutoFixture;
using AutoFixture.AutoMoq;

using Backend.API.Controllers;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Tests.Controllers;

[TestFixture]
[Category("Unit")]
[Category("Controller")]
[Category("Auth")]
public class EntraAuthControllerTests
{
    private IFixture _fixture = null!;
    private EntraAuthController _sut = null!;

    [SetUp]
    public void SetUp()
    {
        _fixture = new Fixture().Customize(new AutoMoqCustomization());
        _sut = _fixture.Build<EntraAuthController>().OmitAutoProperties().Create();
    }

    private void SetUser(params (string Type, string Value)[] claims) =>
        _sut.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    claims.Select(c => new Claim(c.Type, c.Value)),
                    authenticationType: "Bearer"))
            }
        };

    [Test]
    public void WhoAmI_UserToken_ReturnsUserIdentity()
    {
        // Arrange
        SetUser(
            ("oid", "user-oid"),
            ("azp", "client-app-id"),
            ("preferred_username", "user@example.com"),
            ("roles", "Funds.Read"),
            ("roles", "Funds.Write"),
            ("scp", "Funds.Read Funds.Write"));

        // Act
        var result = _sut.WhoAmI();

        // Assert
        Assert.That(result.Value, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(result.Value!.CallerType, Is.EqualTo("user"));
            Assert.That(result.Value.ObjectId, Is.EqualTo("user-oid"));
            Assert.That(result.Value.ClientAppId, Is.EqualTo("client-app-id"));
            Assert.That(result.Value.UserName, Is.EqualTo("user@example.com"));
            Assert.That(result.Value.Roles, Is.EqualTo(new[] { "Funds.Read", "Funds.Write" }));
            Assert.That(result.Value.Scopes, Is.EqualTo(new[] { "Funds.Read", "Funds.Write" }));
        });
    }

    [Test]
    public void WhoAmI_AppToken_ReturnsAppIdentity()
    {
        // Arrange
        SetUser(
            ("oid", "app-oid"),
            ("azp", "job-client-id"),
            ("idtyp", "app"),
            ("roles", "Funds.Read"));

        // Act
        var result = _sut.WhoAmI();

        // Assert
        Assert.That(result.Value, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(result.Value!.CallerType, Is.EqualTo("app"));
            Assert.That(result.Value.ObjectId, Is.EqualTo("app-oid"));
            Assert.That(result.Value.ClientAppId, Is.EqualTo("job-client-id"));
            Assert.That(result.Value.UserName, Is.Null);
            Assert.That(result.Value.Roles, Is.EqualTo(new[] { "Funds.Read" }));
            Assert.That(result.Value.Scopes, Is.Empty);
        });
    }
}
