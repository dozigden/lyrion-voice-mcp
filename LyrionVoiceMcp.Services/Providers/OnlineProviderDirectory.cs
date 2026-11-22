using System.Collections.Concurrent;
using LyrionVoiceMcp.Abstractions.Providers;

namespace LyrionVoiceMcp.Services.Providers;

public sealed record OnlineProviderStatus(string Id, string DisplayName, ProviderConfigurationStatus Status, string? Failure = null);

// Only the last discovery result is process-wide. Provider clients live in the scope of each operation.
public sealed class OnlineProviderSnapshot
{
    private readonly ConcurrentDictionary<string, OnlineProviderStatus> statuses = new(StringComparer.OrdinalIgnoreCase);

    private volatile bool startupRequested;
    internal bool StartupRequested => startupRequested;
    internal void MarkStartupRequested() => startupRequested = true;

    public OnlineProviderStatus? Find(string id) => statuses.GetValueOrDefault(id);

    internal void Publish(OnlineProviderStatus status) => statuses[status.Id] = status;
}

public sealed class OnlineProviderDirectory(
    IEnumerable<IExplicitSearchSource> searchSources,
    IEnumerable<IOnlineProvider> otherProviders,
    OnlineProviderSnapshot snapshot)
{
    public IExplicitSearchSource? FindSearchSource(string id) =>
        searchSources.SingleOrDefault(source => string.Equals(source.ProviderId, id.Trim(), StringComparison.OrdinalIgnoreCase));

    internal IEnumerable<IOnlineProvider> Providers => searchSources.Concat(otherProviders);

    public OnlineProviderStatus Status(IOnlineProvider source) => snapshot.Find(source.ProviderId)
        ?? new(source.ProviderId, source.DisplayName, ProviderConfigurationStatus.Unknown);

    public OnlineProviderStatus[] GetAll() => Providers.Select(Status)
        .OrderBy(provider => provider.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();

    public OnlineProviderStatus[] GetConfiguredSearchSources() => searchSources.Select(Status)
        .Where(provider => provider.Status == ProviderConfigurationStatus.Configured)
        .OrderBy(provider => provider.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
}
