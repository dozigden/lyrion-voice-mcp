using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Abstractions.Providers;
using LyrionVoiceMcp.Ef.Abstractions.DataAccess;
using LyrionVoiceMcp.Ef.Abstractions.Jobs;
using Microsoft.Extensions.Logging;

namespace LyrionVoiceMcp.Services.Providers;

internal sealed class ProviderDiscoveryJobHandler(
    OnlineProviderDirectory directory,
    OnlineProviderSnapshot snapshot,
    IJobLogWriter logs,
    ILogger<ProviderDiscoveryJobHandler> logger) : IJobHandler
{
    public string Type => JobTypes.ProviderDiscovery;

    public async Task<JobHandlerResult> HandleAsync(JobContext context, CancellationToken cancellationToken)
    {
        await Task.WhenAll(directory.Providers.Select(source => ProbeAsync(source, context.JobId, cancellationToken)));
        return JobHandlerResult.Succeeded();
    }

    private async Task ProbeAsync(IOnlineProvider source, long jobId, CancellationToken token)
    {
        OnlineProviderStatus status;
        string? warning = null;
        try
        {
            var configuration = await source.GetConfigurationStatusAsync(token);
            status = new(source.ProviderId, source.DisplayName, configuration);
            if (configuration == ProviderConfigurationStatus.Unknown)
                warning = "The provider returned an inconclusive configuration status.";
        }
        catch (Exception exception) when (!token.IsCancellationRequested)
        {
            logger.LogDebug(exception, "Could not confirm configuration of provider {ProviderId}.", source.ProviderId);
            status = new(source.ProviderId, source.DisplayName, ProviderConfigurationStatus.Unknown,
                (exception as LmsRequestException)?.Message);
            warning = exception.Message;
        }

        token.ThrowIfCancellationRequested();
        snapshot.Publish(status);
        if (warning is not null)
        {
            await logs.WriteAsync(jobId, JobLogLevel.Warning,
                $"{source.DisplayName} configuration check: {warning}", new { providerId = source.ProviderId }, token);
        }
    }
}

public sealed class ProviderDiscovery(
    IDbContextScopeFactory scopes, IJobRepository repository, IJobService jobs,
    IJobLifecycleGate gate, TimeProvider clock, OnlineProviderSnapshot snapshot)
{
    public async Task<bool> IsActiveAsync(CancellationToken token)
    {
        if (!snapshot.StartupRequested) return true;
        return await HasActiveJobAsync(token);
    }

    private async Task<bool> HasActiveJobAsync(CancellationToken token)
    {
        using var scope = scopes.CreateReadOnly();
        return await repository.GetLatestActiveByTypeAsync(JobTypes.ProviderDiscovery, token) is not null;
    }

    public Task EnqueueAsync(bool startup, CancellationToken token) => gate.ExecuteAsync(async cancellation =>
    {
        if (startup && snapshot.StartupRequested) return;
        if (await HasActiveJobAsync(cancellation))
        {
            if (startup) snapshot.MarkStartupRequested();
            return;
        }

        var correlation = startup ? "startup" : "manual";
        var request = new CreateJob(JobTypes.ProviderDiscovery, "{}", clock.GetUtcNow(),
            $"{correlation}:{JobTypes.ProviderDiscovery}:{Guid.NewGuid():N}");
        if (await jobs.EnqueueAsync(request, cancellation) is JobEnqueueRejected rejected)
            throw new InvalidOperationException(rejected.Message);
        if (startup) snapshot.MarkStartupRequested();
    }, token);
}
