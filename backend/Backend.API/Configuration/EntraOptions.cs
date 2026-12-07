namespace Backend.API.Configuration;

/// <summary>
/// Microsoft Entra ID settings for validating access tokens issued for the backend API.
/// Neither value is a secret. When either is empty, Entra authentication is disabled
/// and every Entra-protected endpoint returns 401.
/// </summary>
public sealed record EntraOptions
{
    public const string SectionName = "Entra";

    /// <summary>Directory (tenant) ID that issues the tokens.</summary>
    public string TenantId { get; init; } = string.Empty;

    /// <summary>Application (client) ID of the backend API app registration.</summary>
    public string ClientId { get; init; } = string.Empty;

    /// <summary>Entra sign-in host.</summary>
    public string Instance { get; init; } = "https://login.microsoftonline.com/";

    public bool IsEnabled => !string.IsNullOrWhiteSpace(TenantId) && !string.IsNullOrWhiteSpace(ClientId);

    /// <summary>Expected <c>iss</c> claim of v2.0 access tokens.</summary>
    public string Issuer => $"{Instance.TrimEnd('/')}/{TenantId}/v2.0";

    /// <summary>Accepted <c>aud</c> values: the client ID (v2.0 tokens) and the Application ID URI.</summary>
    public IReadOnlyList<string> Audiences => [ClientId, $"api://{ClientId}"];
}
