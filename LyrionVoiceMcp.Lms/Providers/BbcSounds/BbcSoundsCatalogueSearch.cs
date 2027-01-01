using System.Text.Json;
using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Abstractions.Providers;
using LyrionVoiceMcp.Abstractions.Providers.BbcSounds;

namespace LyrionVoiceMcp.Lms.Providers.BbcSounds;

internal sealed partial class BbcSoundsClient
{
    private const string GlobalSearch = "globalsearch";
    private const int SearchLimit = 10;

    public async Task<IReadOnlyList<ProviderSearchCandidate>> SearchAsync(string name, CancellationToken cancellationToken)
    {
        var player = await menus.SelectPlayerAsync(cancellationToken);
        var groups = await SearchGroupsAsync(player, name, cancellationToken);
        var shows = await ReadGroupAsync(player, groups, "Search Shows", cancellationToken);
        var episodes = await ReadGroupAsync(player, groups, "Search Episodes", cancellationToken);
        var results = new List<ProviderSearchCandidate>();
        var showIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in shows)
        {
            var url = BbcSoundsMenuClient.FavouriteUrl(row);
            if (url is null || !url.StartsWith(ContainerPrefix, StringComparison.Ordinal))
                throw BbcSoundsMenuClient.InvalidMenu();
            var id = url[ContainerPrefix.Length..];
            if (!Identifier().IsMatch(id) || !showIds.Add(id)) throw BbcSoundsMenuClient.InvalidMenu();
            _ = BbcSoundsMenuClient.BrowsePath(row, GlobalSearch);
            var (title, description) = SplitLabel(BbcSoundsMenuClient.Title(row));
            results.Add(new ProviderSearchCandidate(
                new MediaIdentity(MediaEntityKind.Programme, id, ProviderId), title, "provider_order",
                new BbcBrowseTarget(id, Query: name, Title: title), Detail: description));
        }

        foreach (var episode in await ReadSearchEpisodesAsync(player, episodes, cancellationToken))
        {
            var (title, date) = SplitLabel(episode.Title);
            results.Add(new ProviderSearchCandidate(
                new MediaIdentity(MediaEntityKind.Episode, episode.Id, ProviderId), title, "provider_order",
                null, new BbcEpisodeTarget(null, episode.Id, episode.AudioUrl, name), Detail: date));
        }
        return results;
    }

    private async Task<IReadOnlyList<JsonElement>> SearchGroupsAsync(string player, string query, CancellationToken token)
    {
        var root = await menus.ReadMenuAsync(player, null, token, GlobalSearch, query);
        var provider = FindUnique(root, row => BbcSoundsMenuClient.Title(row) == DisplayName);
        return await menus.ReadMenuAsync(player, BbcSoundsMenuClient.BrowsePath(provider, GlobalSearch), token, GlobalSearch);
    }

    private async Task<JsonElement[]> ReadSearchGroupAsync(string player, string query, string group, CancellationToken token)
    {
        var groups = await SearchGroupsAsync(player, query, token);
        return await ReadGroupAsync(player, groups, group, token);
    }

    private async Task<JsonElement[]> ReadGroupAsync(
        string player, IReadOnlyList<JsonElement> groups, string group, CancellationToken token)
    {
        var entry = FindUnique(groups, row => BbcSoundsMenuClient.Title(row) == group);
        var rows = await menus.ReadMenuAsync(player, BbcSoundsMenuClient.BrowsePath(entry, GlobalSearch), token, GlobalSearch);
        return rows.Where(row => BbcSoundsMenuClient.Text(row, "type") is not ("text" or "header"))
            .Take(SearchLimit).ToArray();
    }

    private async Task<BbcEpisode[]> ReadSearchEpisodesAsync(string player, JsonElement[] rows, CancellationToken token)
    {
        // The plugin builds the Play menus from the search response. Task.WhenAll preserves BBC order.
        var episodes = await Task.WhenAll(rows.Select(row => ReadEpisodeAsync(player, row, GlobalSearch, token)));
        return episodes.OfType<BbcEpisode>().DistinctBy(episode => episode.Id).ToArray();
    }

    private static string FindProgrammePath(IReadOnlyList<JsonElement> shows, string showId)
    {
        var matches = shows.Where(row => BbcSoundsMenuClient.FavouriteUrl(row) == ContainerPrefix + showId)
            .Take(2).ToArray();
        if (matches.Length != 1)
            throw new LmsRequestException("This BBC Sounds programme could not be identified. Search again.");
        return BbcSoundsMenuClient.BrowsePath(matches[0], GlobalSearch);
    }

    private static (string Title, string? Detail) SplitLabel(string label)
    {
        var parts = label.Split('\n', 2, StringSplitOptions.TrimEntries);
        if (parts[0].Length == 0 || label.Length > 4096) throw BbcSoundsMenuClient.InvalidMenu();
        return (parts[0], parts.Length == 2 ? parts[1] : null);
    }
}
