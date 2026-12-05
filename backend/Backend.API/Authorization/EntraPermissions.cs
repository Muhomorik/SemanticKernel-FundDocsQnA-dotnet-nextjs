namespace Backend.API.Authorization;

/// <summary>
/// Permission values as defined on the backend API's Microsoft Entra ID app registration.
/// Each permission has an app role (<c>roles</c> claim: who may do it) and a delegated scope
/// (<c>scp</c> claim: which desktop app may do it for the user). Entra rejects a scope with the
/// same value as an app role, so scopes carry a <c>.Delegated</c> suffix.
/// </summary>
public static class EntraPermissions
{
    /// <summary>App role "Read fund data", assigned to users and app identities.</summary>
    public const string FundsReadRole = "Funds.Read";

    /// <summary>Delegated scope for desktop apps reading fund data on behalf of a user.</summary>
    public const string FundsReadScope = "Funds.Read.Delegated";
}
