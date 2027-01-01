namespace LyrionVoiceMcp.Contracts;

public static class McpPrompts
{
    public const string ServerInstructions = """
        Use get_player_status to find players. Select a player by its returned ID or exact
        unique name. Ask the user if more than one player fits.

        Use search to find media by name or to discover tracks by genre, year or rating.
        Omit provider or use local for library searches. Local searches can also find
        programmes and live stations. For an online catalogue, use a provider listed by
        search and supply only the media name.

        An exactArtistMatch identifies the matching library artist. If a programme or
        station also matches the request, use the user's wording to choose. Ask if the
        intended match is still unclear. The albums returned with an exact artist match
        are a preview. Use discographyBrowseRef to browse that artist's albums.

        Use browse to explore the library, navigate Ratings or find new releases under
        the available provider roots. Follow the browseRef or playRef returned on each
        item. Treat references as opaque. Episode lists follow provider order. Check the
        episode details before choosing the latest one.

        Use play to replace the queue and start playback. Pass the playRefs directly.
        Use manage_queue to append items or insert them next without interrupting playback.
        Clearing the queue stops playback. For multi-item requests, check completedItemCount
        and skippedItems before telling the user what played or was added.
        """;

    public const string Player =
        "An LMS player ID or exact unique player name returned by get_player_status.";

    public static class Search
    {
        public const string Title = "Search for media";

        public const string Description = """
            Search for media by name. For library searches, combine a name with filters
            or use filters alone. A year range can return albums and tracks. Genre and
            rating filters return only tracks.
            Call with no arguments for a selection of local tracks. Do not use * as a wildcard.
            """;

        public const string Name = """
            Optional artist, album, track, playlist, programme, episode, or live station
            name text, up to 500 characters and 20 words.
            Omit it or leave it blank for rating-, genre-, or year-filtered discovery; omit
            every input for broad varied track discovery.
            Do not include constraints or search syntax in the name.
            Wildcards are not supported.
            """;

        public const string Genre = """
            Optional single canonical genre name.
            Matching is case-insensitive but otherwise exact.
            Do not supply a list or put the genre in name.
            """;

        public const string FromYear = """
            Optional inclusive start year, supplied together with toYear.
            It applies to canonical album year and effective track year.
            """;

        public const string ToYear = """
            Optional inclusive end year, supplied together with fromYear.
            It applies to canonical album year and effective track year.
            """;

        public const string Rating = """
            Optional numeric track rating from 0 to 5, including decimals.
            Supply together with ratingMatch; do not put the rating in name.
            """;

        public const string RatingMatch = """
            Optional. Supply with rating.
            Accepted values: exact, at_least.
            """;

        public const string Provider = "Optional. Defaults to 'local' which supports all search options.";

        public static string ConfiguredProviderHelp(string providerNames) => ForAgent($"""
            {Provider}
            Other providers ({providerNames}) only support name-based search.
            """);

        public const string ResultGuidance = """
            When exactArtistMatch is present, artists is empty and albums is a preview.
            Use discographyBrowseRef to browse that artist’s albums. discographyAlbumCount
            reflects any year filter and can differ from the number of albums in the browse
            listing.

            A name can also match a subscribed programme or live station. Resolve competing
            matches before playing. Browse a programme to choose an episode, including when
            the user asks for the latest. Play a station live or browse its menu.

            topTracks contains tracks rated 4 or higher. tracks contains the remaining
            selections.

            Pass a browseRef to browse to see what’s inside an item, such as an artist’s
            albums or a programme’s episodes. Pass a playRef to play to start playback or
            to manage_queue to add the item to the queue.
            """;

        public static string ProviderResultGuidance(string providerDisplayName) => ForAgent($"""
            {providerDisplayName} catalogue matches.
            Pass browseRef to browse to explore artists, albums, playlists or programmes.
            For live radio, use the matching station’s playRef directly. Use its browseRef
            to explore the station menu. Episodes follow provider order. Check the broadcast
            date when choosing a recent episode.
            A name may refer to a person, place, topic or artist. Consider all results and
            ask the user if their intended meaning is unclear.
            Pass playRef to play or manage_queue.
            """);

        public const string DiscographyAlbumCount =
            "Number of distinct albums considered for the matched artist’s preview.";

        public const string TrackRating =
            "Track rating in stars (0 to 5), or null if unavailable.";
    }

    public static class Browse
    {
        public const string Title = "Browse media";

        public const string Description = """
            Browse the library and available media providers.
            Omit browseRef to list the top-level categories, including Ratings.
            Pass a browseRef from search or browse to open that item.
            """;

        public const string BrowseRef = """
            Optional. Use a browseRef returned by search or browse.
            Omit it to list the top-level categories.
            """;

        public const string ResultGuidance = """
            Pass a browseRef to the browse tool to open that location in the library tree.
            Browse results can contain further browseRefs; pass those back to browse to
            continue navigating.
            """;

        public const string TrackRating =
            "Track rating in stars (0 to 5). Included only when browsing by rating.";
    }

    public static class GetPlayerStatus
    {
        public const string Title = "Get player status";

        public const string Description = """
            List all players known to the server. For each player, return its ID, name,
            power and playback state, volume, mute status and what’s playing.
            """;
    }

    public static class ControlPlayer
    {
        public const string Title = "Control a player";

        public const string Description =
            "Control playback or power on the selected player.";

        public const string Action = """
            Required. Accepted values: resume, pause, stop, next, previous, power_on, power_off.
            """;
    }

    public static class Play
    {
        public const string Title = "Play media on a player";

        public const string Description = """
            Replace the selected player’s queue and start playback.
            Pass playRef values directly to play. Do not queue them first.
            The result lists any skipped items.
            """;

        public const string Items =
            "One or more playRef values returned by search or browse, in playback order.";
    }

    public static class GetQueue
    {
        public const string Title = "Get a player’s queue";

        public const string Description =
            "List all items in the selected player’s queue.";
    }

    public static class ManageQueue
    {
        public const string Title = "Manage a player’s queue";

        public const string Description = """
            Add items to the end of the queue or immediately after the current track.
            Clearing the queue stops playback.
            To play a new selection now, pass it directly to play.
            """;

        public const string Action = "Required. Accepted values: clear, append, insert_next.";

        public const string Items = """
            For append or insert_next, supply one or more playRef values from search or browse.
            Omit for clear.
            """;
    }

    public static string ForAgent(string text) =>
        string.Join(" ", text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}
