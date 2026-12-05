using Azure.Monitor.OpenTelemetry.AspNetCore;

using Backend.API.ApplicationCore.Configuration;
using Backend.API.ApplicationCore.Services;
using Backend.API.Authorization;
using Backend.API.Configuration;
using Backend.API.Domain.FundData.Interfaces;
using Backend.API.Domain.Interfaces;
using Backend.API.HealthChecks;
using Backend.API.Infrastructure.FundData;
using Backend.API.Infrastructure.FundData.Repositories;
using Backend.API.Infrastructure.FundData.Services;
using Backend.API.Infrastructure.LLM.Configuration;
using Backend.API.Infrastructure.LLM.Providers;
using Backend.API.Infrastructure.Persistence;
using Backend.API.Infrastructure.Search;
using Backend.API.Middleware;

using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Azure.Cosmos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

using System.Threading.RateLimiting;

using Microsoft.AspNetCore.RateLimiting;

/*
 * Backend API for PDF Q&A Application
 *
 * This application provides a REST API for asking questions about pre-processed PDF documents.
 * It uses Semantic Kernel to orchestrate:
 * - OpenAI for generating query embeddings (same model as Preprocessor for consistency)
 * - Groq API for LLM-based chat completion (zero-cost cloud inference)
 *
 * Key endpoints:
 * - POST /api/ask - Ask a question and get an AI-generated answer with sources
 * - GET /health/live - Liveness probe (always returns Healthy if app is running)
 * - GET /health/ready - Readiness probe (checks if embeddings loaded and dependencies available)
 */

var builder = WebApplication.CreateBuilder(args);

// Ensure environment variables are loaded (required for Azure App Service settings)
builder.Configuration.AddEnvironmentVariables();

// ========================================
// 1. Azure Key Vault Configuration (Production Only)
// ========================================
// In production, load secrets from Azure Key Vault using Managed Identity
// This allows secure access to secrets without storing them in code or config files
if (builder.Environment.IsProduction())
{
    var keyVaultName = Environment.GetEnvironmentVariable("KEY_VAULT_NAME");
    if (!string.IsNullOrWhiteSpace(keyVaultName))
    {
        var keyVaultUri = new Uri($"https://{keyVaultName}.vault.azure.net/");
        builder.Configuration.AddAzureKeyVault(
            keyVaultUri,
            new Azure.Identity.DefaultAzureCredential());
    }
}

// ========================================
// 1.5 Application Insights Configuration (Production Only)
// ========================================
// Configure telemetry and monitoring for production
if (!builder.Environment.IsDevelopment())
{
    var appInsightsConnectionString =
        Environment.GetEnvironmentVariable("APPLICATIONINSIGHTS_CONNECTION_STRING");

    if (!string.IsNullOrWhiteSpace(appInsightsConnectionString))
    {
        builder.Services.AddOpenTelemetry()
            .UseAzureMonitor(options => { options.ConnectionString = appInsightsConnectionString; });

        // Configure logging levels for production to conserve 5GB free tier quota
        // This is already configured in appsettings.Production.json
    }
}

// ========================================
// 2. Configuration Loading
// ========================================
// Load BackendOptions from appsettings.json
var backendOptions = builder.Configuration
    .GetSection("BackendOptions")
    .Get<BackendOptions>();

if (backendOptions == null)
{
    throw new InvalidOperationException("BackendOptions configuration is missing");
}

// Configuration priority: Key Vault (prod) → Environment Variables → appsettings.json
// This allows for secure configuration in production without committing secrets
backendOptions = backendOptions with
{
    VectorStorageType = Enum.TryParse<VectorStorageType>(
        builder.Configuration["BackendOptions:VectorStorageType"]
        ?? Environment.GetEnvironmentVariable("VECTOR_STORAGE_TYPE"),
        true,
        out var parsedStorageType)
        ? parsedStorageType
        : backendOptions.VectorStorageType,
    LlmProvider = LlmProviderExtensions.TryParse(
        builder.Configuration["BackendOptions:LlmProvider"] ?? Environment.GetEnvironmentVariable("LLM_PROVIDER"),
        out var parsedProvider)
        ? parsedProvider
        : backendOptions.LlmProvider,
    OpenAIApiKey = builder.Configuration["BackendOptions:OpenAIApiKey"]
                   ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                   ?? backendOptions.OpenAIApiKey,
    OpenAIChatModel = builder.Configuration["BackendOptions:OpenAIChatModel"]
                      ?? backendOptions.OpenAIChatModel,
    GroqApiKey = builder.Configuration["BackendOptions:GroqApiKey"]
                 ?? Environment.GetEnvironmentVariable("GROQ_API_KEY")
                 ?? backendOptions.GroqApiKey,
    EmbeddingsFilePath = Environment.GetEnvironmentVariable("EMBEDDINGS_PATH")
                         ?? backendOptions.EmbeddingsFilePath,
    CosmosDbEndpoint = builder.Configuration["BackendOptions:CosmosDbEndpoint"]
                       ?? Environment.GetEnvironmentVariable("COSMOSDB_ENDPOINT")
                       ?? backendOptions.CosmosDbEndpoint,
    CosmosDbDatabaseName = builder.Configuration["BackendOptions:CosmosDbDatabaseName"]
                           ?? backendOptions.CosmosDbDatabaseName,
    EmbeddingApiKey = builder.Configuration["BackendOptions:EmbeddingApiKey"]
                      ?? backendOptions.EmbeddingApiKey,
    AzureSqlConnectionString = builder.Configuration["BackendOptions:AzureSqlConnectionString"]
                               ?? backendOptions.AzureSqlConnectionString
};

// Validate the appropriate API key is set for the selected provider
if (backendOptions.LlmProvider == LlmProvider.OpenAI && string.IsNullOrWhiteSpace(backendOptions.OpenAIApiKey))
{
    Console.WriteLine("ERROR: LlmProvider is set to 'OpenAI' but OpenAIApiKey is not configured.");
    Console.WriteLine("  Set via: dotnet user-secrets set 'BackendOptions:OpenAIApiKey' 'sk-...'");
    Console.WriteLine("  Or environment variable: OPENAI_API_KEY");
}

if (backendOptions.LlmProvider == LlmProvider.Groq)
{
    if (string.IsNullOrWhiteSpace(backendOptions.OpenAIApiKey))
    {
        Console.WriteLine("WARNING: OpenAIApiKey is not set. Still required for embeddings generation.");
        Console.WriteLine("  Set via: dotnet user-secrets set 'BackendOptions:OpenAIApiKey' 'sk-...'");
        Console.WriteLine("  Or environment variable: OPENAI_API_KEY");
    }

    if (string.IsNullOrWhiteSpace(backendOptions.GroqApiKey))
    {
        Console.WriteLine("ERROR: LlmProvider is set to 'Groq' but GroqApiKey is not configured.");
        Console.WriteLine("  Set via: dotnet user-secrets set 'BackendOptions:GroqApiKey' 'gsk_...'");
        Console.WriteLine("  Or environment variable: GROQ_API_KEY");
    }
}

// Validate Cosmos DB configuration if CosmosDb storage type is selected
Console.WriteLine($"Vector Storage Type: {backendOptions.VectorStorageType}");
if (backendOptions.VectorStorageType == VectorStorageType.CosmosDb)
{
    if (string.IsNullOrWhiteSpace(backendOptions.CosmosDbEndpoint))
    {
        Console.WriteLine("ERROR: VectorStorageType is 'CosmosDb' but CosmosDbEndpoint is not configured.");
        Console.WriteLine(
            "  Set via: dotnet user-secrets set 'BackendOptions:CosmosDbEndpoint' 'https://<account>.documents.azure.com:443/'");
    }
    else
    {
        Console.WriteLine($"Cosmos DB Configuration:");
        Console.WriteLine($"  Endpoint: {backendOptions.CosmosDbEndpoint}");
        Console.WriteLine($"  Database: {backendOptions.CosmosDbDatabaseName}");
        Console.WriteLine($"  Container: {backendOptions.CosmosDbContainerName}");
    }

    if (string.IsNullOrWhiteSpace(backendOptions.CosmosDbDatabaseName))
    {
        Console.WriteLine("ERROR: VectorStorageType is 'CosmosDb' but CosmosDbDatabaseName is not configured.");
        Console.WriteLine("  Set via: dotnet user-secrets set 'BackendOptions:CosmosDbDatabaseName' '<database-name>'");
    }

    if (string.IsNullOrWhiteSpace(backendOptions.EmbeddingApiKey))
    {
        Console.WriteLine("WARNING: EmbeddingApiKey not set. Embedding API endpoints will be inaccessible.");
        Console.WriteLine("  Set via: dotnet user-secrets set 'BackendOptions:EmbeddingApiKey' '<api-key>'");
    }
}

// Register configuration as a singleton for dependency injection
builder.Services.AddSingleton(backendOptions);

// Log CORS configuration for debugging
Console.WriteLine($"CORS Configuration:");
Console.WriteLine($"  AllowedOrigins count: {backendOptions.AllowedOrigins.Length}");
foreach (var origin in backendOptions.AllowedOrigins)
{
    Console.WriteLine($"  - {origin}");
}

// ========================================
// 3. Cosmos DB Client Configuration (Conditional)
// ========================================
// Only register CosmosClient if Cosmos DB storage type is selected
if (backendOptions.VectorStorageType == VectorStorageType.CosmosDb)
{
    builder.Services.AddSingleton<CosmosClient>(sp =>
    {
        // Production: Use Managed Identity (recommended - no secrets to manage)
        if (builder.Environment.IsProduction())
        {
            Console.WriteLine("Registering CosmosClient with Managed Identity (DefaultAzureCredential)");
            return new CosmosClient(
                backendOptions.CosmosDbEndpoint,
                new Azure.Identity.DefaultAzureCredential(),
                new CosmosClientOptions { ConnectionMode = ConnectionMode.Direct });
        }

        // Development: Use Connection String from User Secrets
        var connectionString = builder.Configuration["BackendOptions:CosmosDbConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Cosmos DB connection string not configured. " +
                "Set via: dotnet user-secrets set 'BackendOptions:CosmosDbConnectionString' 'AccountEndpoint=...;AccountKey=...;'");
        }

        Console.WriteLine("Registering CosmosClient with Connection String (development mode)");
        return new CosmosClient(connectionString, new CosmosClientOptions { ConnectionMode = ConnectionMode.Direct });
    });
}

// ========================================
// 4. Semantic Kernel Configuration
// ========================================
// Only initialize Semantic Kernel if API keys are configured
// This allows the app to start without keys (health endpoints work, but /api/ask won't)
var hasApiKeys = !string.IsNullOrWhiteSpace(backendOptions.OpenAIApiKey) &&
                 (backendOptions.LlmProvider == LlmProvider.OpenAI ||
                  (backendOptions.LlmProvider == LlmProvider.Groq &&
                   !string.IsNullOrWhiteSpace(backendOptions.GroqApiKey)));

if (hasApiKeys)
{
    var kernelBuilder = Kernel.CreateBuilder();

    // Configure OpenAI for embeddings generation
    // IMPORTANT: Must use the same model as the Preprocessor for vector space compatibility
    // Using text-embedding-3-small for cost-effective embeddings (~$0.02 per 1M tokens)
#pragma warning disable SKEXP0010
    kernelBuilder.AddOpenAIEmbeddingGenerator(
        backendOptions.OpenAIEmbeddingModel,
        backendOptions.OpenAIApiKey);
#pragma warning restore SKEXP0010

    // Configure Chat Completion Service based on the selected provider
    switch (backendOptions.LlmProvider)
    {
        case LlmProvider.OpenAI:
            // Use OpenAI directly for chat completion
            Console.WriteLine($"Configuring OpenAI chat completion: {backendOptions.OpenAIChatModel}");

            kernelBuilder.AddOpenAIChatCompletion(
                backendOptions.OpenAIChatModel,
                backendOptions.OpenAIApiKey);
            break;

        case LlmProvider.Groq:
            // Use Groq via OpenAI-compatible API
            Console.WriteLine($"Configuring Groq chat completion: {backendOptions.GroqModel}");

            var groqHttpClient = new HttpClient
            {
                BaseAddress = new Uri(backendOptions.GroqApiUrl ?? "https://api.groq.com/openai/v1")
            };

            kernelBuilder.AddOpenAIChatCompletion(
                backendOptions.GroqModel ?? "llama-3.3-70b-versatile",
                backendOptions.GroqApiKey!,
                httpClient: groqHttpClient);
            break;
    }

    // Build the kernel and register it as a singleton
    var kernel = kernelBuilder.Build();
    builder.Services.AddSingleton(kernel);

    // Extract and register the embedding service separately
    // MemoryService needs direct access to IEmbeddingGenerator
    // to generate embeddings for search queries
    builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
    {
        var k = sp.GetRequiredService<Kernel>();
        return k.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
    });

    // Extract and register the chat completion service separately
    // LLM providers need direct access to IChatCompletionService
    builder.Services.AddSingleton<IChatCompletionService>(sp =>
    {
        var k = sp.GetRequiredService<Kernel>();
        return k.GetRequiredService<IChatCompletionService>();
    });
}

// ========================================
// 5. DDD Layer Services Registration
// ========================================

// Register Configuration Interfaces (extracted from BackendOptions)
var openAiConfig = OpenAiConfiguration.FromBackendOptions(backendOptions);
var groqConfig = GroqConfiguration.FromBackendOptions(backendOptions);
var appOptions = ApplicationOptions.Create(backendOptions);

builder.Services.AddSingleton<IOpenAiConfiguration>(openAiConfig);
builder.Services.AddSingleton<IGroqConfiguration>(groqConfig);
builder.Services.AddSingleton(appOptions);

// Only register AI-dependent services if API keys are configured
if (hasApiKeys)
{
    // Domain layer services
    builder.Services.AddSingleton<IUserQuestionSanitizer,
        Backend.API.Domain.Services.UserQuestionSanitizer>();

    // Infrastructure layer - Repository & Semantic Search (Conditional based on VectorStorageType)
    if (backendOptions.VectorStorageType == VectorStorageType.InMemory)
    {
        Console.WriteLine("Registering InMemory vector storage (FileBasedDocumentRepository + InMemorySemanticSearch)");
        builder.Services.AddSingleton<IDocumentRepository, FileBasedDocumentRepository>();
        builder.Services.AddSingleton<ISemanticSearch, InMemorySemanticSearch>();
    }
    else if (backendOptions.VectorStorageType == VectorStorageType.CosmosDb)
    {
        Console.WriteLine("Registering Cosmos DB vector storage (CosmosDbDocumentRepository + CosmosDbSemanticSearch)");
        builder.Services.AddSingleton<IDocumentRepository, CosmosDbDocumentRepository>();
        builder.Services.AddSingleton<ISemanticSearch, CosmosDbSemanticSearch>();
    }

    // Infrastructure layer - Embedding generator adapter
    builder.Services.AddSingleton<Backend.API.Domain.Interfaces.IEmbeddingGenerator,
        Backend.API.Infrastructure.LLM.SemanticKernel.SemanticKernelEmbeddingGenerator>();

    // Infrastructure layer - LLM providers
    builder.Services.AddSingleton<OpenAiProvider>();
    builder.Services.AddSingleton<GroqProvider>();
    builder.Services.AddSingleton<LlmProviderFactory>();

    // Register selected LLM provider via factory
    builder.Services.AddSingleton<ILlmProvider>(sp =>
        sp.GetRequiredService<LlmProviderFactory>().CreateProvider());

    // ApplicationCore layer - Application services
    builder.Services.AddSingleton<IRagPromptBuilder, RagPromptBuilder>();
    builder.Services.AddSingleton<IQuestionAnsweringService,
        QuestionAnsweringService>();
}

// ========================================
// 5.5 Fund Data Services (Azure SQL)
// ========================================
// Always register so FundsController can be constructed by DI.
// The controller returns 503 when Azure SQL is not configured;
// the DbContext factory throws InvalidOperationException as a safety net.
var hasAzureSql = !string.IsNullOrWhiteSpace(backendOptions.AzureSqlConnectionString);

if (hasAzureSql)
{
    Console.WriteLine($"Azure SQL: Configured (fund data sync enabled)");
    builder.Services.AddDbContextFactory<FundDataDbContext>(options =>
        options.UseSqlServer(
            backendOptions.AzureSqlConnectionString,
            sqlOptions => sqlOptions.EnableRetryOnFailure()));
}
else
{
    Console.WriteLine("Azure SQL: Not configured (fund data sync endpoints will return 503)");
    builder.Services.AddDbContextFactory<FundDataDbContext>(options =>
        throw new InvalidOperationException(
            "Azure SQL connection string not configured. " +
            "Set via: dotnet user-secrets set 'BackendOptions:AzureSqlConnectionString' '<connection-string>'"));
}


builder.Services.AddScoped<IFundProfileRepository, EfCoreFundProfileRepository>();
builder.Services.AddScoped<IFundHistoryRepository, EfCoreFundHistoryRepository>();
builder.Services.AddScoped<ICountryRepository, EfCoreCountryRepository>();
builder.Services.AddScoped<ISectorRepository, EfCoreSectorRepository>();
builder.Services.AddScoped<IFundCountryAllocationRepository, EfCoreFundCountryAllocationRepository>();
builder.Services.AddScoped<IFundSectorAllocationRepository, EfCoreFundSectorAllocationRepository>();
builder.Services.AddScoped<IFundSyncService, FundSyncService>();
builder.Services.AddScoped<IOwnershipFlowService, OwnershipFlowService>();
builder.Services.AddScoped<IFundLatestNavService, FundLatestNavService>();
// Singleton: caches the parsed methods.json between requests
builder.Services.AddSingleton<IFundClusterFiles, FundClusterFiles>();
builder.Services.AddMemoryCache();

// ========================================
// 6. ASP.NET Core Services Configuration
// ========================================
// Controllers for REST API endpoints
builder.Services.AddControllers();

// HTTP Client Factory (used by health checks)
builder.Services.AddHttpClient();

// Health Checks
var healthChecksBuilder = builder.Services.AddHealthChecks();
if (hasApiKeys)
{
    healthChecksBuilder.AddCheck<MemoryServiceHealthCheck>(
        "memory_service",
        tags: new[] { "ready" });
}

// Cosmos DB health check (only when Cosmos DB storage is enabled)
if (backendOptions.VectorStorageType == VectorStorageType.CosmosDb)
{
    healthChecksBuilder.AddCheck<CosmosDbHealthCheck>(
        "cosmosdb",
        tags: new[] { "ready" });
}

// Azure SQL health check (only when Azure SQL is configured)
if (hasAzureSql)
{
    healthChecksBuilder.AddCheck<AzureSqlHealthCheck>(
        "azure_sql",
        tags: new[] { "ready" });
}

// Swagger/OpenAPI for API documentation (Development only)
// Note: Registered only in Development to avoid Microsoft.OpenApi version conflicts in production
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();
}

// CORS configuration for frontend
// Origins configured via appsettings.json or Azure App Service Configuration (BackendOptions__AllowedOrigins__0, etc.)
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (backendOptions.AllowedOrigins.Length > 0)
        {
            policy.WithOrigins(backendOptions.AllowedOrigins)
                .AllowAnyMethod()
                .AllowAnyHeader();
        }
        else if (builder.Environment.IsProduction())
        {
            // Production: require explicit CORS configuration
            // This prevents unintended cross-origin requests in production
            policy.WithOrigins() // Empty origins list - all CORS requests blocked
                .AllowAnyMethod()
                .AllowAnyHeader();
        }
        else
        {
            // Development: allow all origins for easier testing
            policy.AllowAnyOrigin()
                .AllowAnyMethod()
                .AllowAnyHeader();
        }
    });
});

// Rate limiting (built-in ASP.NET Core .NET 8+) - DoS protection
builder.Services.AddRateLimiter(options =>
{
    // Create the ApiRateLimit policy required by [EnableRateLimiting("ApiRateLimit")] attribute
    options.AddFixedWindowLimiter(
        "ApiRateLimit",
        rateLimitOptions =>
        {
            rateLimitOptions.PermitLimit = 60; // 60 requests per minute
            rateLimitOptions.Window = TimeSpan.FromMinutes(1);
            rateLimitOptions.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
            rateLimitOptions.QueueLimit = 5; // Allow 5 requests to queue
        });

    // Set OnRejected handler to return proper HTTP 429 response with Retry-After hint
    options.OnRejected = (context, token) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.Headers.RetryAfter = "5";
        return ValueTask.CompletedTask;
    };
});

// Microsoft Entra ID token validation for endpoints with [Authorize(Policy = ...)]
// Additive: endpoints without [Authorize] and the API key middleware are unaffected.
// TenantId/ClientId are not secrets; when either is empty, Entra-protected endpoints return 401.
var entraOptions = builder.Configuration
    .GetSection(EntraOptions.SectionName)
    .Get<EntraOptions>() ?? new EntraOptions();
builder.Services.AddEntraAuthentication(entraOptions);
Console.WriteLine(entraOptions.IsEnabled
    ? $"Entra ID: Enabled (issuer {entraOptions.Issuer})"
    : "Entra ID: Not configured (Entra-protected endpoints will return 401)");

// Kestrel request limits - DoS protection against large payloads
builder.Services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(options =>
{
    //Even with batch-size 10, the embeddings are too large (each embedding is 1536 floats = ~6KB, plus metadata).
    options.Limits.MaxRequestBodySize = 10 * 1024 * 1024; // 10MB max request size (for embedding uploads)
});

var app = builder.Build();

// ========================================
// 6.5 Register FundDataPlugin on Kernel
// ========================================
if (hasApiKeys && hasAzureSql)
{
    var kernel = app.Services.GetRequiredService<Kernel>();
    var dbContextFactory = app.Services.GetRequiredService<IDbContextFactory<FundDataDbContext>>();
    var fundDataPlugin = new Backend.API.Infrastructure.FundData.Plugins.FundDataPlugin(dbContextFactory);
    kernel.Plugins.AddFromObject(fundDataPlugin, "FundData");
    Console.WriteLine($"✓ FundDataPlugin registered on Kernel ({kernel.Plugins.Count} plugin(s))");
}
else
{
    Console.WriteLine("⚠ FundDataPlugin not registered (hasApiKeys: {0}, hasAzureSql: {1})", hasApiKeys, hasAzureSql);
}

// ========================================
// 7. Initialize Repository (DDD Architecture)
// ========================================
// Load embeddings on startup (fail fast if there are configuration issues)
if (hasApiKeys)
{
    try
    {
        // Initialize DDD repository
        var repository = app.Services.GetRequiredService<IDocumentRepository>();
        await repository.InitializeAsync();
        Console.WriteLine($"✓ Document repository initialized with {repository.GetChunkCount()} chunks");
    }
    catch (Exception ex)
    {
        // Provide helpful error messages for common issues
        Console.WriteLine($"✗ Failed to initialize document repository: {ex.Message}");
        Console.WriteLine($"  Make sure:");
        Console.WriteLine($"  1. The embeddings file exists at: {backendOptions.EmbeddingsFilePath}");
        Console.WriteLine($"  2. OpenAI API key is set and valid");
        Console.WriteLine($"  3. Internet connectivity is available for OpenAI API");
        throw; // Re-throw to prevent an app from starting in a broken state
    }
}
else
{
    Console.WriteLine("⚠ API keys not configured - AI services disabled");
    Console.WriteLine("  Set GroqApiKey and OpenAIApiKey in user secrets or environment variables");
    Console.WriteLine("  Health endpoints will work, but /api/ask will return 503");
}

// ========================================
// 7.5 Azure SQL Auto-Migration
// ========================================
if (hasAzureSql)
{
    try
    {
        // "The operation was canceled" in GetFedAuthToken = Entra token acquisition timed out
        // (Authentication=Active Directory Default). Locally, launchSettings pins
        // AZURE_TOKEN_CREDENTIALS=AzureCliCredential, so run `az login` if it reappears.

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FundDataDbContext>();
        await db.Database.MigrateAsync();
        var profileCount = await db.FundProfiles.CountAsync();
        Console.WriteLine($"✓ Azure SQL initialized ({profileCount} fund profiles)");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"✗ Azure SQL migration failed: {ex.Message}");
        throw;
    }
}

// ========================================
// 7. Middleware Pipeline Configuration
// ========================================
// Swagger UI only in development
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Enable CORS before authorization
app.UseCors();

// Enable rate limiting middleware - DoS protection
app.UseRateLimiter();

// API key authentication for protected endpoints (embeddings + fund data)
// Must be registered before UseAuthorization
if (backendOptions.VectorStorageType == VectorStorageType.CosmosDb || hasAzureSql)
{
    app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
}

// Entra ID bearer tokens (sets User for [Authorize] endpoints)
app.UseAuthentication();

// Authorization middleware (currently no auth, but prepared for future)
app.UseAuthorization();

// Map controller endpoints
app.MapControllers();

// Map health check endpoints
// Liveness probe: Always returns Healthy if the app is running
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false // Don't run any health checks, just return Healthy
});

// Readiness probe: Checks if embeddings are loaded and external dependencies are available
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});

// ========================================
// 8. Startup Information
// ========================================
Console.WriteLine($"Backend API starting...");
Console.WriteLine($"Environment: {builder.Environment.EnvironmentName}");
Console.WriteLine($"Embeddings: {backendOptions.EmbeddingsFilePath}");
Console.WriteLine($"LLM Provider: {backendOptions.LlmProvider}");

switch (backendOptions.LlmProvider)
{
    case LlmProvider.OpenAI:
        Console.WriteLine($"OpenAI Chat Model: {backendOptions.OpenAIChatModel}");
        break;
    case LlmProvider.Groq:
        Console.WriteLine($"Groq Model: {backendOptions.GroqModel}");
        Console.WriteLine($"Groq API URL: {backendOptions.GroqApiUrl}");
        break;
}

Console.WriteLine($"OpenAI Embedding Model: {backendOptions.OpenAIEmbeddingModel}");

// Run the application
app.Run();