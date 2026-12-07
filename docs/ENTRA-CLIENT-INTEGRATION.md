# Calling the Fund Insights API with Microsoft Entra ID

How a client app (desktop app, CLI tool, background job) gets a Microsoft Entra ID access token and calls an Entra-protected endpoint of the backend. For how the backend validates tokens, see [backend/README.md](../backend/README.md#microsoft-entra-id-authentication). For the design background, see [BackendAuthOverview.md](BackendAuthOverview.md).

> [!NOTE]
> Only endpoints marked with `[Authorize(Policy = ...)]` use Entra ID. Public endpoints (`/api/ask`, `/health/*`, …) need no token, and `/api/funds/*` and `/api/embeddings/*` still use the old `Authorization: ApiKey <key>` header.

## How it works

```mermaid
sequenceDiagram
    participant C as Client app
    participant E as Microsoft Entra ID
    participant B as Fund Insights API

    C->>E: Token for api://<api-client-id>/<scope> (first time: sign-in, later: silent)
    E->>E: Is the user assigned the role? Is this app allowed the scope?
    E-->>C: Access token (about 1 hour)
    C->>B: GET /api/... Authorization: Bearer <token>
    B->>B: Validate signature, tenant, audience, expiry, role (+ scope)
    B-->>C: 200 / 401 / 403
```

- The client never stores a secret. Desktop and CLI apps are *public clients*. Azure-hosted jobs use a *managed identity*.
- The SDK (`Azure.Identity`) caches the token and refreshes it before it expires.
- The backend accepts a token only if it was issued by our tenant, for our API, and carries the right permission.

## Permissions

| Permission | App role (`roles` claim) | Delegated scope (`scp` claim) | Endpoints |
| --- | --- | --- | --- |
| Read fund data | `Funds.Read` | `Funds.Read.Delegated` | `GET /api/fund-nav/latest`, `GET /api/entra/whoami` (test endpoint) |

What each kind of caller needs:

| Caller | Needs | Requests scope |
| --- | --- | --- |
| Desktop app or CLI tool (a user is signed in) | The **user** holds the role **and** the **app** is authorized for the delegated scope | `api://<api-client-id>/Funds.Read.Delegated` |
| Background job (no user, managed identity) | The **job's identity** holds the role | `api://<api-client-id>/.default` |

> [!TIP]
> Call `GET /api/entra/whoami` first. It returns the caller type, roles and scopes the backend sees, which settles most "why 401/403?" questions in one request.

## Values you need

| Value | Placeholder in this guide | Secret? |
| --- | --- | --- |
| Tenant ID | `<tenant-id>` | No |
| API client ID (Fund Insights API) | `<api-client-id>` | No |
| Application ID URI | `api://<api-client-id>` | No |
| Your client app's ID | `<client-app-id>` | No |
| Backend base URL | `<backend-url>` | No |

None of these are secrets, so they can go in the client's normal config (`appsettings.json`, user settings). Keep them out of public repos anyway.

### Where to find them in the Azure portal

All Entra items are under **portal.azure.com → Microsoft Entra ID** (or **entra.microsoft.com**).

| Value | Where |
| --- | --- |
| **Tenant ID** | Entra ID → **Overview** → *Tenant ID*. Or run `az account show --query tenantId -o tsv`. |
| **API client ID** | Entra ID → **App registrations** → **All applications** → *Fund Insights API* → **Overview** → *Application (client) ID* |
| **Application ID URI** | Same **Overview** page → *Application ID URI*, or **Expose an API** at the top |
| **Full scope name** | *Fund Insights API* → **Expose an API** → *Scopes defined by this API* (copy icon next to each scope) |
| **App role values** | *Fund Insights API* → **App roles** → *Value* column |
| **Your client app's ID** | Entra ID → **App registrations** → *your app* → **Overview** → *Application (client) ID* |
| **API's enterprise app object ID** (only for managed identity role assignment) | Entra ID → **Enterprise apps** → *Fund Insights API* → **Properties** → *Object ID* |
| **Managed identity object ID** | *Your Function App / App Service* → **Settings → Identity** → **System assigned** → *Object (principal) ID* |
| **Your user's object ID** (to check `whoami` output) | Entra ID → **Users** → *you* → *Object ID* |
| **Backend base URL** | **App Services** → *the backend* → **Overview** → *Default domain* (prefix `https://`) |

> [!WARNING] Two different object IDs
> The **app registration** and the **enterprise app** of the same API have the same *Application (client) ID* but **different Object IDs**. Role assignments (`appRoleAssignedTo`) need the **enterprise app's** Object ID.

## Step 1: Register the client app (desktop app or CLI tool)

Skip this step for background jobs with a managed identity, and go to [Background job](#option-c-background-job-managed-identity).

Go to **Entra ID → App registrations → + New registration**:

| Field | Value |
| --- | --- |
| Name | `<your app name>` |
| Supported account types | **Single tenant only** |
| Redirect URI | Platform **Public client/native (mobile & desktop)**, value `http://localhost` |

→ **Register**, then note the *Application (client) ID* (`<client-app-id>`).

Then, depending on the credential you use (see Step 3):

| Credential | Extra setting on the client registration |
| --- | --- |
| `InteractiveBrowserCredential` | Nothing more (`http://localhost` is enough) |
| `InteractiveBrowserCredential` with the Windows broker | **Authentication** → add redirect URI `ms-appx-web://Microsoft.AAD.BrokerPlugin/<client-app-id>` |
| `DeviceCodeCredential` | **Authentication** → **Advanced settings** → **Allow public client flows** = **Yes** |

Never add a client secret or certificate. Public clients don't use one.

## Step 2: Get access (done by the API owner)

These two steps happen on the **API** side and need an admin of the tenant.

### 2.1 Authorize the client app for its scopes

*Fund Insights API* → **Expose an API** → **Authorized client applications** → **+ Add a client application**

- Client ID: `<client-app-id>`
- Authorized scopes: tick only what the app needs, e.g. `Funds.Read.Delegated`

This also means no consent prompt on first sign-in.

### 2.2 Make sure the user holds the role

Entra ID → **Enterprise apps** → *Fund Insights API* → **Users and groups** → **+ Add user/group** → user → role (e.g. *Read fund data*) → **Assign**.

The API has *Assignment required = Yes*, so users without a role get no token at all. On Entra ID Free, roles can only be assigned to individual users, not groups.

## Step 3: Get a token in code

NuGet: `Azure.Identity` (plus `Azure.Identity.Broker` for the Windows broker).

### Option A: Desktop app (WPF)

```csharp
using Azure.Identity;

var options = new InteractiveBrowserCredentialOptions
{
    TenantId = "<tenant-id>",
    ClientId = "<client-app-id>",
    // Encrypted on-disk cache (DPAPI on Windows), so restarts don't need a new sign-in
    TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = "<your-app-name>" },
    // Load the record saved after the first sign-in (see below); null on first run
    AuthenticationRecord = savedRecord
};

var credential = new InteractiveBrowserCredential(options);
```

After the first interactive sign-in, save the `AuthenticationRecord` so later starts are silent:

```csharp
// First run: sign in once and store the record (not a secret: it only says which account to use)
var record = await credential.AuthenticateAsync(
    new TokenRequestContext(["api://<api-client-id>/Funds.Read.Delegated"]));
await using var file = File.Create(recordPath);
await record.SerializeAsync(file);

// Later runs
await using var stream = File.OpenRead(recordPath);
var savedRecord = await AuthenticationRecord.DeserializeAsync(stream);
```

For the Windows account picker instead of a browser window, use `InteractiveBrowserCredentialBrokerOptions(windowHandle)` from `Azure.Identity.Broker` and add the broker redirect URI from Step 1.

### Option B: CLI tool

```csharp
using Azure.Identity;

var credential = new DeviceCodeCredential(new DeviceCodeCredentialOptions
{
    TenantId = "<tenant-id>",
    ClientId = "<client-app-id>",
    TokenCachePersistenceOptions = new TokenCachePersistenceOptions { Name = "<your-app-name>" },
    DeviceCodeCallback = (code, _) =>
    {
        // "To sign in, use a web browser to open https://microsoft.com/devicelogin and enter the code ..."
        Console.WriteLine(code.Message);
        return Task.CompletedTask;
    }
});
```

Requires *Allow public client flows = Yes* on the client registration. Use the `AuthenticationRecord` pattern from Option A to avoid a new code on every run.

### Option C: Background job (managed identity)

No client registration and no sign-in. The job's managed identity gets the role directly.

**1. Turn on the identity**: *Function App / App Service* → **Settings → Identity** → **System assigned** → **On** → **Save**. Note the *Object (principal) ID*.

**2. Assign the role to it** (the portal can't do this for managed identities, so use the CLI once):

```bash
API_APP_ID="<api-client-id>"
MI_OBJECT_ID="<managed-identity-object-id>"

API_SP_ID=$(az ad sp show --id "$API_APP_ID" --query id -o tsv)
ROLE_ID=$(az ad sp show --id "$API_APP_ID" --query "appRoles[?value=='Funds.Read'].id" -o tsv)

az rest --method POST \
  --uri "https://graph.microsoft.com/v1.0/servicePrincipals/$API_SP_ID/appRoleAssignedTo" \
  --body "{\"principalId\":\"$MI_OBJECT_ID\",\"resourceId\":\"$API_SP_ID\",\"appRoleId\":\"$ROLE_ID\"}"
```

Afterwards the assignment shows up under *Fund Insights API* → **Users and groups**, where it can also be removed.

**3. Code**:

```csharp
using Azure.Identity;

var credential = new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);
// App-only tokens always use the .default scope
var scope = "api://<api-client-id>/.default";
```

> [!NOTE]
> Managed identity tokens are cached by Azure for up to 24 hours, so a role change can take that long to apply.

## Step 4: Attach the token to every request

One `DelegatingHandler` works with all three credentials:

```csharp
using System.Net.Http.Headers;
using Azure.Core;

public sealed class BearerTokenHandler(TokenCredential credential, string[] scopes) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Cached in memory; renewed automatically shortly before expiry
        var token = await credential.GetTokenAsync(new TokenRequestContext(scopes), cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return await base.SendAsync(request, cancellationToken);
    }
}
```

Wire it up with `IHttpClientFactory`:

```csharp
string[] scopes = ["api://<api-client-id>/Funds.Read.Delegated"]; // ".default" for a managed identity

services.AddSingleton<TokenCredential>(credential);
services
    .AddHttpClient("FundInsights", c => c.BaseAddress = new Uri("<backend-url>"))
    .AddHttpMessageHandler(sp => new BearerTokenHandler(sp.GetRequiredService<TokenCredential>(), scopes));
```

Rules:

- Never store, log or commit tokens. Let `Azure.Identity` cache them.
- Request only the scopes the app was authorized for.
- In unit tests, mock `TokenCredential`.

## Step 5: Verify

```text
GET <backend-url>/api/entra/whoami
Authorization: Bearer <token>
```

Expected for a desktop app:

```json
{
  "callerType": "user",
  "objectId": "<your user object id>",
  "clientAppId": "<client-app-id>",
  "userName": "<your sign-in name>",
  "roles": ["Funds.Read"],
  "scopes": ["Funds.Read.Delegated"]
}
```

For a managed identity: `callerType` is `app`, `userName` is `null` and `scopes` is empty.

Quick test without writing code, using the Azure CLI as the client. This only works if the Azure CLI (`04b07795-8ddb-461a-bbee-02f9e1bf7b46`) is an authorized client application of the API:

```powershell
$token = az account get-access-token --scope "api://<api-client-id>/Funds.Read.Delegated" --query accessToken -o tsv
curl.exe -H "Authorization: Bearer $token" <backend-url>/api/entra/whoami
```

## Troubleshooting

### Errors when getting the token (from Entra)

| Error | Cause | Fix |
| --- | --- | --- |
| `AADSTS65001` consent required | The client app isn't authorized for that scope | Step 2.1: authorize the client ID for the scope |
| `AADSTS50105` user not assigned to a role | The user holds no role on the API (Assignment required) | Step 2.2: assign the role |
| `AADSTS501051` application not assigned to a role | Managed identity without a role | Option C step 2 |
| `AADSTS50011` redirect URI mismatch | Redirect URI missing on the client registration | Step 1: add `http://localhost` (or the broker URI) under *Mobile and desktop* |
| `AADSTS7000218` client_assertion or client_secret required | Device code flow while public client flows are off | Step 1: *Allow public client flows* = Yes |
| `AADSTS500011` resource principal not found | Wrong `api://` URI or wrong tenant | Check the Application ID URI and tenant ID |

Failed token requests also appear in Entra ID → **Monitoring & health → Sign-in logs** (filter by application or resource), with the reason.

### Errors from the backend

| Status | Meaning | Check |
| --- | --- | --- |
| `401` | No valid token: missing, expired, wrong API, wrong tenant, or the backend has no `Entra` settings | Decode the token at jwt.ms: `aud` must be `<api-client-id>` (or `api://<api-client-id>`), `iss` must end in `/<tenant-id>/v2.0`, `ver` must be `2.0` |
| `403` | Valid token, missing permission | Decode the token: `roles` must contain the role; for user tokens `scp` must contain the delegated scope |

Role changes reach the token only at the next refresh (up to about 1 hour for users, up to 24 hours for managed identities). Restart the app or sign in again to test sooner.
