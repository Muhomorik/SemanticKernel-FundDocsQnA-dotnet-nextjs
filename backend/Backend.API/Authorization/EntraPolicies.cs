namespace Backend.API.Authorization;

/// <summary>
/// Authorization policy names for Microsoft Entra ID protected endpoints, used in <c>[Authorize(Policy = ...)]</c>.
/// </summary>
public static class EntraPolicies
{
    public const string FundsRead = "FundsRead";
}
