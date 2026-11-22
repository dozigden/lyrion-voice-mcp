using LyrionVoiceMcp.Contracts;
using LyrionVoiceMcp.Api.Configuration;
using LyrionVoiceMcp.Api.Diagnostics;
using LyrionVoiceMcp.Api.Endpoints;
using LyrionVoiceMcp.Api.Tools;
using LyrionVoiceMcp.Api;
using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Ef;
using LyrionVoiceMcp.Lms;
using LyrionVoiceMcp.Search;
using LyrionVoiceMcp.Services;
using ModelContextProtocol.Protocol;

var builder = WebApplication.CreateBuilder(args);

if (builder.Environment.IsDevelopment()
    && string.Equals(
        builder.Configuration["LyrionVoiceMcpDevelopment:LoadLocalSettings"],
        "true",
        StringComparison.OrdinalIgnoreCase))
{
    var localSettingsPath = Path.GetFullPath(Path.Combine(
        builder.Environment.ContentRootPath,
        "..",
        ".data",
        "dev",
        "appsettings.local.json"));
    builder.Configuration.AddJsonFile(localSettingsPath, optional: true, reloadOnChange: false);
    builder.Configuration.AddEnvironmentVariables();
}

var buildInfo = LyrionVoiceMcpBuildInfo.FromConfiguration(
    builder.Configuration,
    builder.Environment,
    typeof(Program).Assembly);
var lmsSettings = LmsConnectionSettings.FromValues(
    builder.Configuration["LyrionVoiceMcpLms:ServerId"],
    builder.Configuration["LyrionVoiceMcpLms:BaseUrl"],
    builder.Configuration["LyrionVoiceMcpLms:RequestTimeoutSeconds"]);
var applicationDatabaseSettings = ApplicationDatabaseSettings.FromValues(
    builder.Environment.ContentRootPath,
    builder.Configuration["LyrionVoiceMcpPersistence:DatabasePath"]);
var observationSettings = SearchObservationSettings.FromValue(
    builder.Configuration["LyrionVoiceMcpObservations:RetentionDays"]);
var operationalSettings = OperationalSettings.FromValues(
    builder.Configuration["LyrionVoiceMcpOperations:JobRetentionDays"],
    builder.Configuration["LyrionVoiceMcpOperations:ErrorRetentionDays"],
    builder.Configuration["LyrionVoiceMcpOperations:ToolCallRetentionDays"],
    builder.Configuration["LyrionVoiceMcpOperations:ToolCallJsonMaximumCharacters"],
    builder.Configuration["LyrionVoiceMcpOperations:TimeZoneId"]);
var operationalSchedules = OperationalSettings.CreateSchedulePolicy(
    ReadBoolean(builder.Configuration["LyrionVoiceMcpOperations:Schedules:CatalogueRefresh:Enabled"], true),
    builder.Configuration["LyrionVoiceMcpOperations:Schedules:CatalogueRefresh:Cron"],
    ReadBoolean(builder.Configuration["LyrionVoiceMcpOperations:Schedules:CatalogueChangeCheck:Enabled"], true),
    builder.Configuration["LyrionVoiceMcpOperations:Schedules:CatalogueChangeCheck:Cron"],
    ReadBoolean(builder.Configuration["LyrionVoiceMcpOperations:Schedules:ErrorLogPurge:Enabled"], true),
    builder.Configuration["LyrionVoiceMcpOperations:Schedules:ErrorLogPurge:Cron"],
    ReadBoolean(builder.Configuration["LyrionVoiceMcpOperations:Schedules:JobHistoryPurge:Enabled"], true),
    builder.Configuration["LyrionVoiceMcpOperations:Schedules:JobHistoryPurge:Cron"],
    ReadBoolean(builder.Configuration["LyrionVoiceMcpOperations:Schedules:ToolCallHistoryPurge:Enabled"], true),
    builder.Configuration["LyrionVoiceMcpOperations:Schedules:ToolCallHistoryPurge:Cron"]);
var searchSettings = ProductionSearchSettings.FromValues(
    builder.Environment.ContentRootPath,
    builder.Configuration["LyrionVoiceMcpSearch:IndexDirectoryPath"]);

builder.Services.AddSingleton(buildInfo);
builder.Services.AddSingleton(new SearchObservationRetentionPolicy(
    observationSettings.RetentionDays));
builder.Services.AddLyrionVoiceMcpEf(applicationDatabaseSettings);
builder.Services.AddSingleton(operationalSettings.ToPolicy());
builder.Services.AddSingleton(operationalSchedules);
builder.Services.AddSingleton(new CatalogueInitialisationPolicy(lmsSettings.IsConfigured));
builder.Services.AddLyrionVoiceMcpLms(lmsSettings, buildInfo.Version);
builder.Services.AddLyrionVoiceMcpProductionSearch(searchSettings);
builder.Services.AddSingleton<ProductionSearchDiagnosticService>();
builder.Services.AddLyrionVoiceMcpServices();
builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation
        {
            Name = "Lyrion Voice MCP",
            Version = buildInfo.Version
        };
        options.ServerInstructions = McpPrompts.ForAgent(McpPrompts.ServerInstructions);
    })
    .WithRequestFilters(filters =>
    {
        filters.AddCallToolFilter(McpToolCallFilter.Create());
        filters.AddListToolsFilter(SearchToolRegistration.AdvertiseConfiguredProviders());
    })
    .WithHttpTransport()
    .WithTools<BrowseTools>(McpToolJson.Options)
    .WithTools<PlayerTools>(McpToolJson.Options)
    .WithTools<QueueTools>(McpToolJson.Options)
    .WithTools<PlaybackTools>(McpToolJson.Options)
    .WithTools([SearchToolRegistration.Create()])
    .WithTools([PlayerControlToolRegistration.Create()])
    .WithTools([QueueManagementToolRegistration.Create()]);

var app = builder.Build();

await app.Services.InitialiseLyrionVoiceMcpEfAsync(CancellationToken.None);
await app.Services.GetRequiredService<ISearchObservationStore>()
    .InitialiseAsync(CancellationToken.None);
await app.Services.GetRequiredService<ICatalogueLifecycleService>()
    .RecoverInterruptedRefreshAsync(CancellationToken.None);
await app.Services.GetRequiredService<IToolCallHistoryService>()
    .MarkRunningInterruptedAsync(CancellationToken.None);

app.Logger.LogWarning(
    "Lyrion Voice MCP has no authentication. Do not expose this service to untrusted networks.");

app.UseMiddleware<LyrionVoiceMcp.Api.ApiExceptionLoggingMiddleware>();
app.MapOperationalEndpoints();
app.MapOperationalHistoryEndpoints();
app.MapCatalogueEndpoints();
app.MapEvaluationEndpoints();
app.MapSearchIndexEndpoints();
app.MapSearchObservationEndpoints();
app.MapMcp("/mcp");

app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        if (string.Equals(context.File.Name, "index.html", StringComparison.OrdinalIgnoreCase))
        {
            ApplySpaShellCacheHeaders(context.Context.Response);
        }
    }
});

app.MapFallback(async context =>
{
    if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var webRootPath = app.Environment.WebRootPath;
    var indexPath = string.IsNullOrWhiteSpace(webRootPath)
        ? null
        : Path.Combine(webRootPath, "index.html");

    if (indexPath is null || !File.Exists(indexPath))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    ApplySpaShellCacheHeaders(context.Response);
    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.SendFileAsync(indexPath);
});

app.Run();

static void ApplySpaShellCacheHeaders(HttpResponse response)
{
    response.Headers.CacheControl = "no-cache, must-revalidate";
    response.Headers.Pragma = "no-cache";
}

static bool ReadBoolean(string? value, bool defaultValue = false) =>
    string.IsNullOrWhiteSpace(value)
        ? defaultValue
        : bool.TryParse(value, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"The configured boolean value '{value}' is invalid.");

public partial class Program;
