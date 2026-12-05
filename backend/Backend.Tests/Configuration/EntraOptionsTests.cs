using AutoFixture;

using Backend.API.Configuration;

namespace Backend.Tests.Configuration;

[TestFixture]
[Category("Unit")]
[Category("Auth")]
public class EntraOptionsTests
{
    private const string TenantId = "00000000-0000-0000-0000-00000000000a";
    private const string ClientId = "00000000-0000-0000-0000-00000000000b";

    private IFixture _fixture = null!;

    [SetUp]
    public void SetUp() => _fixture = new Fixture();

    private EntraOptions CreateOptions(string tenantId, string clientId) =>
        _fixture.Build<EntraOptions>()
            .OmitAutoProperties()
            .With(x => x.TenantId, tenantId)
            .With(x => x.ClientId, clientId)
            .Create();

    [TestCase(TenantId, ClientId, true)]
    [TestCase("", ClientId, false)]
    [TestCase(TenantId, "", false)]
    [TestCase(" ", " ", false)]
    public void IsEnabled_GivenIds_ReturnsExpected(string tenantId, string clientId, bool expected)
    {
        // Arrange
        var sut = CreateOptions(tenantId, clientId);

        // Act
        var result = sut.IsEnabled;

        // Assert
        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public void Issuer_DefaultInstance_ReturnsV2Issuer()
    {
        // Arrange
        var sut = CreateOptions(TenantId, ClientId);

        // Act
        var result = sut.Issuer;

        // Assert
        Assert.That(result, Is.EqualTo($"https://login.microsoftonline.com/{TenantId}/v2.0"));
    }

    [Test]
    public void Issuer_InstanceWithoutTrailingSlash_ReturnsV2Issuer()
    {
        // Arrange
        var sut = CreateOptions(TenantId, ClientId) with { Instance = "https://login.microsoftonline.com" };

        // Act
        var result = sut.Issuer;

        // Assert
        Assert.That(result, Is.EqualTo($"https://login.microsoftonline.com/{TenantId}/v2.0"));
    }

    [Test]
    public void Audiences_Enabled_ContainsClientIdAndApplicationIdUri()
    {
        // Arrange
        var sut = CreateOptions(TenantId, ClientId);

        // Act
        var result = sut.Audiences;

        // Assert
        Assert.That(result, Is.EquivalentTo(new[] { ClientId, $"api://{ClientId}" }));
    }
}
