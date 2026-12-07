using System.Security.Claims;

using AutoFixture;
using AutoFixture.AutoMoq;

using Backend.API.Authorization;

using Microsoft.AspNetCore.Authorization;

namespace Backend.Tests.Authorization;

[TestFixture]
[Category("Unit")]
[Category("Auth")]
public class EntraPermissionAuthorizationHandlerTests
{
    private static readonly EntraPermissionRequirement FundsRead = new(EntraPermissions.FundsReadRole, EntraPermissions.FundsReadScope);

    private IFixture _fixture = null!;
    private EntraPermissionAuthorizationHandler _sut = null!;

    [SetUp]
    public void SetUp()
    {
        _fixture = new Fixture().Customize(new AutoMoqCustomization());
        _sut = _fixture.Create<EntraPermissionAuthorizationHandler>();
    }

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(
            claims.Select(c => new Claim(c.Type, c.Value)),
            authenticationType: "Bearer"));

    private async Task<bool> AuthorizeAsync(ClaimsPrincipal user)
    {
        var context = new AuthorizationHandlerContext(new[] { FundsRead }, user, resource: null);
        await _sut.HandleAsync(context);
        return context.HasSucceeded;
    }

    // ─── User tokens (desktop apps): role AND scope ──────────────────────────

    [Test]
    public async Task HandleAsync_UserTokenWithRoleAndScope_Succeeds()
    {
        // Arrange
        var user = Principal(("roles", "Funds.Read"), ("scp", "Funds.Read.Delegated"));

        // Act
        var result = await AuthorizeAsync(user);

        // Assert
        Assert.That(result, Is.True);
    }

    [Test]
    public async Task HandleAsync_UserTokenWithScopeInList_Succeeds()
    {
        // Arrange
        var user = Principal(("roles", "Funds.Read"), ("scp", "Funds.Write.Delegated Funds.Read.Delegated"));

        // Act
        var result = await AuthorizeAsync(user);

        // Assert
        Assert.That(result, Is.True);
    }

    [Test]
    public async Task HandleAsync_UserTokenWithRoleButOtherScope_Fails()
    {
        // Arrange: the user may read, but this app was only granted another scope
        var user = Principal(("roles", "Funds.Read"), ("scp", "Funds.Write.Delegated"));

        // Act
        var result = await AuthorizeAsync(user);

        // Assert
        Assert.That(result, Is.False);
    }

    [Test]
    public async Task HandleAsync_UserTokenWithScopeButNoRole_Fails()
    {
        // Arrange: the app may read, but the user doesn't hold the role
        var user = Principal(("roles", "Funds.Write"), ("scp", "Funds.Read.Delegated"));

        // Act
        var result = await AuthorizeAsync(user);

        // Assert
        Assert.That(result, Is.False);
    }

    [Test]
    public async Task HandleAsync_UserTokenWithScopeNamedLikeRole_Fails()
    {
        // Arrange: the delegated scope has its own name (Entra forbids scope = role value)
        var user = Principal(("roles", "Funds.Read"), ("scp", "Funds.Read"));

        // Act
        var result = await AuthorizeAsync(user);

        // Assert
        Assert.That(result, Is.False);
    }

    [Test]
    public async Task HandleAsync_RoleWithDifferentCasing_Fails()
    {
        // Arrange
        var user = Principal(("roles", "funds.read"), ("scp", "funds.read.delegated"));

        // Act
        var result = await AuthorizeAsync(user);

        // Assert
        Assert.That(result, Is.False);
    }

    // ─── App-only tokens (background jobs): role only ────────────────────────

    [Test]
    public async Task HandleAsync_AppTokenWithRole_Succeeds()
    {
        // Arrange
        var app = Principal(("idtyp", "app"), ("roles", "Funds.Read"));

        // Act
        var result = await AuthorizeAsync(app);

        // Assert
        Assert.That(result, Is.True);
    }

    [Test]
    public async Task HandleAsync_AppTokenWithoutRole_Fails()
    {
        // Arrange
        var app = Principal(("idtyp", "app"), ("roles", "Funds.Write"));

        // Act
        var result = await AuthorizeAsync(app);

        // Assert
        Assert.That(result, Is.False);
    }

    [Test]
    public async Task HandleAsync_RoleWithoutScopeOrAppTokenType_Fails()
    {
        // Arrange: neither a user token (no scp) nor an app token (no idtyp=app)
        var unknown = Principal(("roles", "Funds.Read"));

        // Act
        var result = await AuthorizeAsync(unknown);

        // Assert
        Assert.That(result, Is.False);
    }

    [Test]
    public async Task HandleAsync_UnauthenticatedPrincipal_Fails()
    {
        // Arrange
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("roles", "Funds.Read"), new Claim("scp", "Funds.Read.Delegated") }));

        // Act
        var result = await AuthorizeAsync(anonymous);

        // Assert
        Assert.That(result, Is.False);
    }
}
