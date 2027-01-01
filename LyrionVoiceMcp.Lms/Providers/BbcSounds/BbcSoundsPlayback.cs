using System.Text.Json;
using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Abstractions.Providers.BbcSounds;

namespace LyrionVoiceMcp.Lms.Providers.BbcSounds;

internal sealed partial class BbcSoundsClient
{
    public async Task<IReadOnlyDictionary<BbcEpisodeTarget, BbcPreparedEpisode>> PrepareEpisodesAsync(
        string playerId, IReadOnlyList<BbcEpisodeTarget> targets, CancellationToken cancellationToken)
    {
        // Keep verified URLs local to this request, including when several references share a query.
        var prepared = new Dictionary<BbcEpisodeTarget, BbcPreparedEpisode>();
        foreach (var batch in targets.Where(ValidTarget).GroupBy(target => target.Query))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (batch.Key is null)
                {
                    var subscriptions = await ReadShowsAsync(playerId, cancellationToken);
                    foreach (var show in batch.GroupBy(target => target.ShowId))
                    {
                        var location = subscriptions.SingleOrDefault(item => item.Show.Id == show.Key);
                        if (location is not null)
                            await PrepareProgrammeAsync(show, location.Path, "bbcsounds");
                    }
                    continue;
                }

                var groups = await SearchGroupsAsync(playerId, batch.Key, cancellationToken);
                var direct = batch.Where(target => target.ShowId is null).ToArray();
                if (direct.Length > 0) await PrepareDirectEpisodesAsync(groups, direct);

                var programmes = batch.Where(target => target.ShowId is not null)
                    .GroupBy(target => target.ShowId).ToArray();
                if (programmes.Length == 0) continue;
                var shows = await ReadGroupAsync(playerId, groups, "Search Shows", cancellationToken);
                foreach (var programme in programmes)
                {
                    try
                    {
                        var path = FindProgrammePath(shows, programme.Key!);
                        await PrepareProgrammeAsync(programme, path, GlobalSearch);
                    }
                    catch (LmsRequestException)
                    {
                        // A missing programme does not invalidate other matches from this query.
                    }
                }
            }
            catch (LmsRequestException)
            {
                // A failed search does not invalidate items resolved from other queries.
            }
        }
        return prepared;

        async Task PrepareDirectEpisodesAsync(IReadOnlyList<JsonElement> groups, BbcEpisodeTarget[] selected)
        {
            JsonElement[] rows;
            try
            {
                rows = await ReadGroupAsync(playerId, groups, "Search Episodes", cancellationToken);
            }
            catch (LmsRequestException)
            {
                return;
            }
            var episodes = await Task.WhenAll(rows.Select(row => TryReadEpisodeAsync(row, GlobalSearch)));
            var byId = episodes.OfType<BbcEpisode>().DistinctBy(episode => episode.Id)
                .ToDictionary(episode => episode.Id);
            foreach (var target in selected)
            {
                if (byId.TryGetValue(target.EpisodeId, out var episode)) Add(target, episode);
            }
        }

        void Add(BbcEpisodeTarget target, BbcEpisode episode) =>
            prepared[target] = new BbcPreparedEpisode(playerId, episode.Id, episode.AudioUrl);

        async Task PrepareProgrammeAsync(IEnumerable<BbcEpisodeTarget> selected, string path, string command)
        {
            var pending = selected.GroupBy(target => target.EpisodeId).ToDictionary(group => group.Key);
            try
            {
                await foreach (var row in menus.ReadCollectionAsync(playerId, path, cancellationToken, command))
                {
                    var episode = await TryReadEpisodeAsync(row, command);
                    if (episode is null || !pending.Remove(episode.Id, out var matches)) continue;
                    foreach (var target in matches) Add(target, episode);
                    if (pending.Count == 0) break;
                }
            }
            catch (LmsRequestException)
            {
                // Keep verified items if a later programme page cannot be read.
            }
        }

        async Task<BbcEpisode?> TryReadEpisodeAsync(JsonElement row, string command)
        {
            try
            {
                return await ReadEpisodeAsync(playerId, row, command, cancellationToken);
            }
            catch (LmsRequestException)
            {
                // A failed Play menu only makes that episode unavailable.
                return null;
            }
        }
    }
}
