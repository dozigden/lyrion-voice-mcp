using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Abstractions.Providers;
using LyrionVoiceMcp.Abstractions.Providers.BbcSounds;
using LyrionVoiceMcp.Services.Providers.BbcSounds;
using Microsoft.Extensions.Logging.Abstractions;

namespace LyrionVoiceMcp.Services.Tests.Providers;

public sealed class BbcSoundsSourcesTests
{
    [Fact]
    public async Task PlayAndQueueShouldEachPrepareOnceAndUseFreshUrlsInSubmissionOrder()
    {
        var references = new ReferenceCodecTestContext();
        var client = new Client();
        var source = new BbcSoundsPlaybackSource(client);
        var selector = new PlayerSelectorResolver();
        var play = new PlaybackService(client, client, selector, references.Resolver,
            NullSearchObservationStore.Instance, TimeProvider.System, NullLogger<PlaybackService>.Instance, [source]);
        var queue = new QueueManagementService(client, client, selector, references.Resolver,
            NullSearchObservationStore.Instance, TimeProvider.System, NullLogger<QueueManagementService>.Instance, [source]);
        var items = new[] { "first", "missing", "last" }.Select(id => references.Search.Encode(
            new SearchResultReferenceValue(Guid.NewGuid().ToString("N"),
                new MediaIdentity(MediaEntityKind.Episode, id, BbcSoundsProvider.Id),
                ProviderMediaTarget: new BbcEpisodeTarget(null, id, $"sounds://_old_{id}", "Harbour")))).ToArray();
        var token = TestContext.Current.CancellationToken;

        var played = Assert.IsType<PlaybackSucceeded>(await play.PlayAsync("Quiet Room", items, token));
        var queued = Assert.IsType<QueueManagementSucceeded>(await queue.ManageAsync(
            "Quiet Room", QueueManagementCommand.InsertNext, items, token));

        Assert.Equal(2, client.Preparations);
        Assert.Equal(2, played.CompletedItemCount);
        Assert.Equal(2, queued.CompletedItemCount);
        Assert.Equal(2, Assert.Single(played.SkippedItems).Index);
        Assert.Equal(2, Assert.Single(queued.SkippedItems).Index);
        Assert.Equal(["Load:sounds://_fresh1_first", "Add:sounds://_fresh1_last",
            "Insert:sounds://_fresh2_last", "Insert:sounds://_fresh2_first"], client.Submissions);
    }

    [Fact]
    public void MusicFiltersAndNameFreeSearchShouldNotSearchSubscriptions()
    {
        var index = new Index();
        var source = new BbcSoundsSearchSource(index, new StationIndex());
        foreach (var criteria in new[] { new SearchCriteria(null), new SearchCriteria("Mira", Genre: "Folk"),
            new SearchCriteria("Mira", FromYear: 2000, ToYear: 2020), new SearchCriteria("Mira", new RatingSearchConstraint(4, RatingMatchMode.Exact)) })
        {
            Assert.Empty(source.Search(criteria, TestContext.Current.CancellationToken).Candidates);
        }
        Assert.Equal(0, index.SearchCalls);
    }

    [Fact]
    public async Task EpisodeReferenceShouldRetainProgrammeSelectionCorrelationAndDisplayMetadata()
    {
        var references = new ReferenceCodecTestContext();
        var correlation = Guid.NewGuid().ToString("N");
        var source = new BbcSoundsBrowseSource(new Index(), new StationIndex(), new Client(), references.Browse);

        var page = Assert.IsType<BrowseSucceeded>(await source.BrowseAsync(new BbcBrowseTarget("showa"), correlation,
            TestContext.Current.CancellationToken));

        var episode = Assert.Single(page.Items);
        Assert.False(episode.HasBrowseReference);
        Assert.True(episode.HasPlayReference);
        var resolved = references.Resolver.Resolve(episode.Reference)!;
        Assert.Equal(correlation, resolved.SearchCorrelationId);
        Assert.IsType<BbcEpisodeTarget>(resolved.Media.ProviderTarget);
        Assert.Equal(ReferenceDisplayKind.Episode, references.DisplayMetadata.Resolve(episode.Reference)!.Kind);
        Assert.Equal("The Mira Vale Show", episode.Album);
    }

    [Fact]
    public async Task SearchedProgrammeShouldBrowseOutsideSubscriptionsAndRetainTheQueryForPlayback()
    {
        var references = new ReferenceCodecTestContext();
        var source = new BbcSoundsBrowseSource(new Index(), new StationIndex(), new Client(), references.Browse);
        var programme = new BbcBrowseTarget("showb", Query: "Harbour", Title: "Paper Harbour");
        var correlation = Guid.NewGuid().ToString("N");

        var page = Assert.IsType<BrowseSucceeded>(await source.BrowseAsync(programme, correlation,
            TestContext.Current.CancellationToken));

        var episode = Assert.Single(page.Items);
        var resolved = references.Resolver.Resolve(episode.Reference)!;
        var target = Assert.IsType<BbcEpisodeTarget>(resolved.Media.ProviderTarget);
        Assert.Equal(programme.Query, target.Query);
        Assert.Equal(programme.ShowId, target.ShowId);
        Assert.Equal(programme.Title, episode.Album);
        Assert.Equal(correlation, resolved.SearchCorrelationId);
    }

    [Fact]
    public async Task ExplicitSearchShouldMakeLiveStationsPlayableWithoutBrowsing()
    {
        var references = new ReferenceCodecTestContext();
        var client = new Client();
        var source = new BbcSoundsCatalogueSource(new Catalogue(), new StationIndex { SearchResult = true });
        var token = TestContext.Current.CancellationToken;
        var matches = await source.SearchAsync("Fictional Radio", token);

        Assert.Equal([MediaEntityKind.Programme, MediaEntityKind.Episode, MediaEntityKind.Station],
            matches.Select(match => match.Identity.Kind));
        var station = matches[2];
        var handle = references.Search.Encode(new SearchResultReferenceValue(
            Guid.NewGuid().ToString("N"), station.Identity, ProviderTarget: station.BrowseTarget,
            ProviderMediaTarget: station.MediaTarget));
        var play = new PlaybackService(client, client, new PlayerSelectorResolver(), references.Resolver,
            NullSearchObservationStore.Instance, TimeProvider.System, NullLogger<PlaybackService>.Instance,
            [new BbcSoundsPlaybackSource(client)]);

        var result = Assert.IsType<PlaybackSucceeded>(await play.PlayAsync("Quiet Room", [handle], token));

        Assert.Equal(1, result.CompletedItemCount);
        Assert.Equal("Load:sounds://_LIVE_stationa", Assert.Single(client.Submissions));
        Assert.IsType<BbcStationBrowseTarget>(references.Search.TryDecode(handle)!.ProviderTarget);
    }

    [Fact]
    public async Task ExplicitSearchShouldKeepCatalogueMatchesWhenStationIndexIsUnavailable()
    {
        var source = new BbcSoundsCatalogueSource(new Catalogue(), new StationIndex { Available = false });
        var results = await source.SearchAsync("Harbour", TestContext.Current.CancellationToken);
        Assert.Equal([MediaEntityKind.Programme, MediaEntityKind.Episode], results.Select(match => match.Identity.Kind));
    }

    [Fact]
    public void StationSearchShouldReturnAnIndependentBrowsableAndPlayableCandidate()
    {
        var stations = new StationIndex { SearchResult = true };
        var source = new BbcSoundsSearchSource(new Index(), stations);

        var candidate = Assert.Single(source.Search(
            new SearchCriteria("Fictional Radio"), TestContext.Current.CancellationToken).Candidates,
            item => item.Identity.Kind == MediaEntityKind.Station);

        Assert.IsType<BbcStationBrowseTarget>(candidate.BrowseTarget);
        Assert.IsType<BbcAudioTarget>(candidate.MediaTarget);
        Assert.Equal("stationa", candidate.Identity.Id);
    }

    [Fact]
    public async Task StationBrowseItemShouldCarryOneCorrelatedBrowseAndPlayReference()
    {
        var references = new ReferenceCodecTestContext();
        var source = new BbcSoundsBrowseSource(new Index(), new StationIndex(), new Client(), references.Browse);
        var correlation = Guid.NewGuid().ToString("N");

        var page = Assert.IsType<BrowseSucceeded>(await source.BrowseAsync(
            new BbcStationRootBrowseTarget(), correlation, TestContext.Current.CancellationToken));
        var station = Assert.Single(page.Items);
        var decoded = references.Browse.TryDecode(station.Reference)!;
        var playable = references.Resolver.Resolve(station.Reference)!;

        Assert.True(station.HasBrowseReference);
        Assert.True(station.HasPlayReference);
        Assert.Equal(correlation, decoded.SearchCorrelationId);
        Assert.IsType<BbcStationBrowseTarget>(decoded.ProviderTarget);
        Assert.IsType<BbcAudioTarget>(playable.Media.ProviderTarget);
        Assert.Equal(ReferenceDisplayKind.Station, references.DisplayMetadata.Resolve(station.Reference)!.Kind);
    }

    private sealed class Index : IBbcSubscriptionIndex
    {
        public int SearchCalls { get; private set; }
        public bool Available => true;
        public IReadOnlyList<BbcShow> Shows => [new("showa", "The Mira Vale Show")];
        public void Publish(BbcSubscriptions subscriptions) => throw new NotSupportedException();
        public IReadOnlyList<BbcShowMatch> Search(string name, CancellationToken token) { SearchCalls++; return []; }
    }
    private sealed class Catalogue : IBbcSoundsCatalogueClient
    {
        public string ProviderId => BbcSoundsProvider.Id;
        public string DisplayName => "BBC Sounds";
        public Task<ProviderConfigurationStatus> GetConfigurationStatusAsync(CancellationToken token) =>
            Task.FromResult(ProviderConfigurationStatus.Configured);
        public Task<IReadOnlyList<ProviderSearchCandidate>> SearchAsync(string name, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<ProviderSearchCandidate>>([
                new(new MediaIdentity(MediaEntityKind.Programme, "show", ProviderId), "Paper Harbour", "provider_order",
                    new BbcBrowseTarget("show", Query: name)),
                new(new MediaIdentity(MediaEntityKind.Episode, "episode", ProviderId), "The Ferry", "provider_order",
                    null, new BbcEpisodeTarget(null, "episode", "sounds://_version_episode", name))
            ]);
    }

    private sealed class StationIndex : IBbcStationIndex
    {
        public bool SearchResult { get; init; }
        public bool Available { get; init; } = true;
        public IReadOnlyList<BbcStation> Stations => [new("stationa", "Fictional Radio", "sounds://_LIVE_stationa")];
        public void Publish(BbcStations stations) => throw new NotSupportedException();
        public IReadOnlyList<BbcStationMatch> Search(string name, CancellationToken token) => SearchResult
            ? [new(Stations[0], "exact_normalised")] : [];
    }
    private sealed class Client : IBbcSoundsClient, ILmsPlaybackClient, ILmsPlayerClient
    {
        public int Preparations { get; private set; }
        public List<string> Submissions { get; } = [];
        public Task<IReadOnlyList<LmsPlayerStatus>> GetPlayersAsync(CancellationToken token) =>
            Task.FromResult<IReadOnlyList<LmsPlayerStatus>>([new("room", "Quiet Room", true, PlayerPlaybackState.Stopped)]);
        public Task<int> GetQueueCountAsync(string player, CancellationToken token) => Task.FromResult(Submissions.Count);
        public Task<int> GetPlayableItemCountAsync(PlayableMedia media, CancellationToken token) => throw new NotSupportedException();
        public Task PowerOnAsync(string player, CancellationToken token) => throw new NotSupportedException();
        public Task LoadAsync(string player, PlayableMedia media, CancellationToken token) => throw new NotSupportedException();
        public Task AddAsync(string player, PlayableMedia media, CancellationToken token) => throw new NotSupportedException();
        public Task InsertAsync(string player, PlayableMedia media, CancellationToken token) => throw new NotSupportedException();
        public Task ClearAsync(string player, CancellationToken token) => throw new NotSupportedException();
        public Task<BbcSubscriptions> ReadSubscriptionsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<BbcStations> ReadStationsAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<BbcEpisodePage> BrowseEpisodesAsync(BbcBrowseTarget location, CancellationToken token) =>
            Task.FromResult(new BbcEpisodePage([new("episodea", "Fictional episode", "sounds://_versiona_episodea")], null));
        public Task<IReadOnlyList<BbcStationMenuItem>> BrowseStationAsync(string id, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<BbcStationMenuItem>> BrowseStationMenuAsync(BbcStationMenuTarget target, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<IReadOnlyDictionary<BbcEpisodeTarget, BbcPreparedEpisode>> PrepareEpisodesAsync(
            string playerId, IReadOnlyList<BbcEpisodeTarget> targets, CancellationToken token)
        {
            Assert.Equal("room", playerId);
            Preparations++;
            return Task.FromResult<IReadOnlyDictionary<BbcEpisodeTarget, BbcPreparedEpisode>>(
                targets.Where(target => target.EpisodeId != "missing").ToDictionary(target => target,
                    target => new BbcPreparedEpisode(playerId, target.EpisodeId, $"sounds://_fresh{Preparations}_{target.EpisodeId}")));
        }
        public Task<bool> IsAvailableAsync(BbcEpisodeTarget target, CancellationToken token) => Task.FromResult(true);
        public Task<bool> IsAvailableAsync(BbcAudioTarget target, CancellationToken token) => Task.FromResult(true);
        public Task SubmitAsync(string player, BbcEpisodeTarget target, ProviderPlaybackCommand command, CancellationToken token) => throw new NotSupportedException();
        public Task SubmitAsync(string player, BbcPreparedEpisode target, ProviderPlaybackCommand command, CancellationToken token)
        {
            Assert.Equal(target.PlayerId, player);
            Submissions.Add($"{command}:{target.AudioUrl}");
            return Task.CompletedTask;
        }
        public Task SubmitAsync(string player, BbcAudioTarget target, ProviderPlaybackCommand command, CancellationToken token)
        {
            Assert.Equal("room", player);
            Assert.Equal(BbcAudioKind.Station, target.Kind);
            Submissions.Add($"{command}:{target.AudioUrl}");
            return Task.CompletedTask;
        }
    }
}
