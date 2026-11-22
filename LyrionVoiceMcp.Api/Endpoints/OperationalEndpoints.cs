using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Api.Configuration;
using LyrionVoiceMcp.Contracts;
using LyrionVoiceMcp.Services.Providers;
using LyrionVoiceMcp.Abstractions.Providers;

namespace LyrionVoiceMcp.Api.Endpoints;

public static class OperationalEndpoints
{
    public static IEndpointRouteBuilder MapOperationalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/health", (IOperationalStatusService service) =>
        {
            var status = service.GetStatus();
            return Results.Ok(new HealthResponse(status.Status));
        });

        endpoints.MapGet("/api/version", (LyrionVoiceMcpBuildInfo buildInfo) =>
            Results.Ok(new VersionResponse(
                buildInfo.Version,
                buildInfo.Channel,
                buildInfo.Build,
                buildInfo.Commit)));

        endpoints.MapGet("/api/lms", async (
            ILmsConnectionStatusService service,
            CancellationToken cancellationToken) =>
        {
            var status = await service.GetStatusAsync(cancellationToken);
            return Results.Ok(new LmsConnectionResponse(
                ToContractStatus(status.State),
                status.ServerId,
                status.BaseUrl,
                status.ServerVersion,
                status.Message));
        });

        endpoints.MapGet("/api/providers", (OnlineProviderDirectory directory) => ProviderRows(directory));
        endpoints.MapGet("/api/providers/refresh", ReadProvidersAsync);
        endpoints.MapPost("/api/providers/refresh", async (ProviderDiscovery discovery, OnlineProviderDirectory directory,
            CancellationToken token) =>
        {
            await discovery.EnqueueAsync(startup: false, token);
            return Results.Accepted("/api/providers/refresh", await ReadProvidersAsync(discovery, directory, token));
        });

        return endpoints;
    }

    private static async Task<OnlineProviderInventoryResponse> ReadProvidersAsync(ProviderDiscovery discovery,
        OnlineProviderDirectory directory, CancellationToken token)
    {
        var refreshing = await discovery.IsActiveAsync(token);
        return new(ProviderRows(directory), refreshing);
    }

    private static OnlineProviderResponse[] ProviderRows(OnlineProviderDirectory directory) =>
        directory.GetAll().Select(provider => new OnlineProviderResponse(
            provider.Id, provider.DisplayName, provider.Status switch
            {
                ProviderConfigurationStatus.Configured => "configured",
                ProviderConfigurationStatus.NotConfigured => "needs_setup",
                ProviderConfigurationStatus.NotInstalled => "not_installed",
                _ => "unknown"
            })).ToArray();

    private static string ToContractStatus(LmsConnectionState state) => state switch
    {
        LmsConnectionState.NotConfigured => "not_configured",
        LmsConnectionState.Online => "online",
        LmsConnectionState.Unavailable => "unavailable",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown LMS connection state.")
    };
}
