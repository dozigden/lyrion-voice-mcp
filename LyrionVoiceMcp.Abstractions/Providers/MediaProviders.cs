namespace LyrionVoiceMcp.Abstractions.Providers;

public abstract record ProviderBrowseTarget(string ProviderId);

public abstract record ProviderMediaTarget(string ProviderId);

public sealed record ProviderSearchCandidate(
    MediaIdentity Identity,
    string Title,
    string MatchSignal,
    ProviderBrowseTarget? BrowseTarget,
    ProviderMediaTarget? MediaTarget = null,
    string? Artist = null,
    string? Album = null,
    string? Detail = null);

public sealed record ProviderSearchResult(
    IReadOnlyList<ProviderSearchCandidate> Candidates,
    LmsSearchRequestObservation Observation);

public enum ProviderConfigurationStatus { Unknown, NotInstalled, NotConfigured, Configured }

public interface IOnlineProvider
{
    string ProviderId { get; }
    string DisplayName { get; }
    Task<ProviderConfigurationStatus> GetConfigurationStatusAsync(CancellationToken cancellationToken);
}

public interface IExplicitSearchSource : IOnlineProvider
{
    Task<IReadOnlyList<ProviderSearchCandidate>> SearchAsync(string name, CancellationToken cancellationToken);
}

public interface IProviderSearchSource
{
    string ProviderId { get; }
    ProviderSearchResult Search(SearchCriteria criteria, CancellationToken cancellationToken);
}

public interface IProviderBrowseSource
{
    string ProviderId { get; }
    Task<IReadOnlyList<BrowseItemResult>> GetRootsAsync(CancellationToken cancellationToken);
    Task<BrowseOutcome> BrowseAsync(
        ProviderBrowseTarget target, string? correlationId, CancellationToken cancellationToken);
}

public enum ProviderPlaybackCommand { Load, Add, Insert }

public sealed record PreparedProviderMedia(ProviderMediaTarget Target, int ItemCount);

public interface IProviderPlaybackSource
{
    string ProviderId { get; }
    Task<int> GetPlayableItemCountAsync(ProviderMediaTarget target, CancellationToken cancellationToken);
    // Return one entry per input in caller order. A null entry means that item is unavailable.
    async Task<PreparedProviderMedia?[]> PrepareAsync(
        string playerId, IReadOnlyList<ProviderMediaTarget> targets, CancellationToken cancellationToken)
    {
        return await Task.WhenAll(targets.Select(PrepareItemAsync));

        async Task<PreparedProviderMedia?> PrepareItemAsync(ProviderMediaTarget target)
        {
            try
            {
                var count = await GetPlayableItemCountAsync(target, cancellationToken);
                return count > 0 ? new PreparedProviderMedia(target, count) : null;
            }
            catch (LmsRequestException)
            {
                return null;
            }
        }
    }

    Task SubmitAsync(string playerId, ProviderMediaTarget target,
        ProviderPlaybackCommand command, CancellationToken cancellationToken);
}

public interface IProviderCatalogueContributor
{
    Task EnqueueRefreshAsync(string correlationId, CancellationToken cancellationToken);
    Task EnqueueRestoreAsync(CancellationToken cancellationToken);
}
