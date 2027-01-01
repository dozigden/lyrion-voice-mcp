using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Abstractions.Providers;

namespace LyrionVoiceMcp.Services.Providers;

internal sealed record PreparedMedia(PlayableMedia Media, int ItemCount);

internal sealed class MediaPlaybackRouter(
    ILmsPlaybackClient local,
    IEnumerable<IProviderPlaybackSource> sources)
{
    private readonly IReadOnlyDictionary<string, IProviderPlaybackSource> providers =
        sources.ToDictionary(source => source.ProviderId, StringComparer.Ordinal);

    private IProviderPlaybackSource Resolve(ProviderMediaTarget target) =>
        providers.TryGetValue(target.ProviderId, out var source)
            ? source : throw new LmsRequestException("The media provider is unavailable.");

    public async Task<PreparedMedia?[]> PrepareAsync(
        string playerId, IReadOnlyList<PlayableMedia> items, CancellationToken cancellationToken)
    {
        var prepared = new PreparedMedia?[items.Count];
        var groups = items.Select((media, index) => (media, index))
            .GroupBy(item => item.media.ProviderTarget?.ProviderId);
        await Task.WhenAll(groups.Select(PrepareGroupAsync));
        return prepared;

        async Task PrepareGroupAsync(IGrouping<string?, (PlayableMedia media, int index)> group)
        {
            if (group.Key is null)
            {
                await Task.WhenAll(group.Select(async item =>
                {
                    var count = await local.GetPlayableItemCountAsync(item.media, cancellationToken);
                    if (count > 0) prepared[item.index] = new PreparedMedia(item.media, count);
                }));
                return;
            }

            if (!providers.TryGetValue(group.Key, out var source)) return;
            var entries = group.ToArray();
            var targets = entries.Select(item => item.media.ProviderTarget!).ToArray();
            var results = await source.PrepareAsync(playerId, targets, cancellationToken);
            for (var i = 0; i < entries.Length; i++)
            {
                if (results[i] is not { ItemCount: > 0 } result) continue;
                var item = entries[i];
                prepared[item.index] = new PreparedMedia(item.media with { ProviderTarget = result.Target }, result.ItemCount);
            }
        }
    }

    public Task LoadAsync(string playerId, PlayableMedia media, CancellationToken cancellationToken) =>
        media.ProviderTarget is { } target
            ? Resolve(target).SubmitAsync(playerId, target, ProviderPlaybackCommand.Load, cancellationToken)
            : local.LoadAsync(playerId, media, cancellationToken);

    public Task AddAsync(string playerId, PlayableMedia media, CancellationToken cancellationToken) =>
        media.ProviderTarget is { } target
            ? Resolve(target).SubmitAsync(playerId, target, ProviderPlaybackCommand.Add, cancellationToken)
            : local.AddAsync(playerId, media, cancellationToken);

    public Task InsertAsync(string playerId, PlayableMedia media, CancellationToken cancellationToken) =>
        media.ProviderTarget is { } target
            ? Resolve(target).SubmitAsync(playerId, target, ProviderPlaybackCommand.Insert, cancellationToken)
            : local.InsertAsync(playerId, media, cancellationToken);

    public Task PowerOnAsync(string playerId, CancellationToken cancellationToken) => local.PowerOnAsync(playerId, cancellationToken);
    public Task<int> GetQueueCountAsync(string playerId, CancellationToken cancellationToken) => local.GetQueueCountAsync(playerId, cancellationToken);
    public Task ClearAsync(string playerId, CancellationToken cancellationToken) => local.ClearAsync(playerId, cancellationToken);
}
