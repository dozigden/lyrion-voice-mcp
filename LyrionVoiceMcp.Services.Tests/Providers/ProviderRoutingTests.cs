using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Abstractions.Providers;
using LyrionVoiceMcp.Services.Providers;
using Microsoft.Extensions.Logging.Abstractions;

namespace LyrionVoiceMcp.Services.Tests.Providers;

public sealed class ProviderRoutingTests
{
    [Fact]
    public async Task RouterShouldDispatchByProviderWithoutChangingPlayerState()
    {
        var local = new LocalPlayback();
        var provider = new FictionalPlayback();
        var router = new MediaPlaybackRouter(local, [provider]);
        var remote = new PlayableMedia(new MediaIdentity(MediaEntityKind.Episode, "episode", "fiction"), new FictionalTarget());

        var prepared = Assert.Single(await router.PrepareAsync("room", [remote], TestContext.Current.CancellationToken));
        Assert.Equal(2, prepared!.ItemCount);
        await router.AddAsync("room", prepared.Media, TestContext.Current.CancellationToken);
        await router.InsertAsync("room", new PlayableMedia(new MediaIdentity(MediaEntityKind.Track, "local")), TestContext.Current.CancellationToken);

        Assert.Equal(new[] { ProviderPlaybackCommand.Add }, provider.Commands);
        Assert.Equal(new[] { "insert" }, local.Commands);
    }

    [Fact]
    public async Task BatchPreparationShouldPreserveOrderAndUseTheVerifiedTargets()
    {
        var local = new LocalPlayback();
        var provider = new FictionalPlayback();
        var router = new MediaPlaybackRouter(local, [provider]);
        var remote = new PlayableMedia(new MediaIdentity(MediaEntityKind.Episode, "episode", "fiction"), new FictionalTarget());
        var track = new PlayableMedia(new MediaIdentity(MediaEntityKind.Track, "local"));
        var token = TestContext.Current.CancellationToken;

        var results = await router.PrepareAsync("room", [remote, track, remote], token);

        Assert.Equal(1, provider.Preparations);
        Assert.Equal([2, 1, 2], results.Select(item => item!.ItemCount));
        Assert.Same(track, results[1]!.Media);
        Assert.Same(provider.Verified, results[0]!.Media.ProviderTarget);
        Assert.Same(provider.Verified, results[2]!.Media.ProviderTarget);
    }

    [Fact]
    public void ProviderSearchFailureShouldReturnSourceEvidenceWithoutThrowing()
    {
        var result = ProviderSearchWork.Read(new FailingSearch(), new SearchCriteria("fiction"),
            NullLogger.Instance, TestContext.Current.CancellationToken);
        Assert.Empty(result.Candidates);
        Assert.Equal(LmsSearchRequestStatus.Failed, result.Observation.Status);
        Assert.Equal("fiction", result.Observation.Source);
    }

    [Fact]
    public void ProgrammeReferencesShouldBeNavigationOnlyAndKeepProviderTargetsOpaque()
    {
        var references = new ReferenceCodecTestContext();
        var target = new FictionalBrowseTarget();
        var reference = references.Search.Encode(new SearchResultReferenceValue(Guid.NewGuid().ToString("N"),
            new MediaIdentity(MediaEntityKind.Programme, "programme", "fiction"), ProviderTarget: target));
        Assert.Same(target, references.Search.TryDecode(reference)!.ProviderTarget);
        Assert.Null(references.Resolver.Resolve(reference));
        Assert.DoesNotContain("fiction", reference, StringComparison.Ordinal);
    }

    [Fact]
    public void ProviderMediaSearchReferencesShouldResolveForBrowsingAndPlayback()
    {
        var references = new ReferenceCodecTestContext();
        var browseTarget = new FictionalBrowseTarget();
        var mediaTarget = new FictionalTarget();
        var reference = references.Search.Encode(new SearchResultReferenceValue(
            Guid.NewGuid().ToString("N"),
            new MediaIdentity(MediaEntityKind.Station, "station", "fiction"),
            new ReferenceDisplayMetadata(ReferenceDisplayKind.Station, "Fictional Radio"),
            browseTarget,
            mediaTarget));

        var decoded = references.Search.TryDecode(reference)!;
        var playable = references.Resolver.Resolve(reference)!;

        Assert.Same(browseTarget, decoded.ProviderTarget);
        Assert.Same(mediaTarget, playable.Media.ProviderTarget);
        Assert.StartsWith("station_", reference, StringComparison.Ordinal);
    }

    private sealed record FictionalTarget() : ProviderMediaTarget("fiction");
    private sealed record FictionalBrowseTarget() : ProviderBrowseTarget("fiction");
    private sealed class FailingSearch : IProviderSearchSource
    {
        public string ProviderId => "fiction";
        public ProviderSearchResult Search(SearchCriteria criteria, CancellationToken token) => throw new InvalidOperationException("Fictional failure");
    }
    private sealed class FictionalPlayback : IProviderPlaybackSource
    {
        public string ProviderId => "fiction";
        public List<ProviderPlaybackCommand> Commands { get; } = [];
        public FictionalTarget Verified { get; } = new();
        public int Preparations { get; private set; }
        public Task<PreparedProviderMedia?[]> PrepareAsync(
            string playerId, IReadOnlyList<ProviderMediaTarget> targets, CancellationToken token)
        {
            Assert.Equal("room", playerId);
            Preparations++;
            return Task.FromResult(targets.Select(_ => (PreparedProviderMedia?)new PreparedProviderMedia(Verified, 2)).ToArray());
        }
        public Task<int> GetPlayableItemCountAsync(ProviderMediaTarget target, CancellationToken token) => Task.FromResult(1);
        public Task SubmitAsync(string player, ProviderMediaTarget target, ProviderPlaybackCommand command, CancellationToken token)
        { Commands.Add(command); return Task.CompletedTask; }
    }
    private sealed class LocalPlayback : ILmsPlaybackClient
    {
        public List<string> Commands { get; } = [];
        public Task<int> GetPlayableItemCountAsync(PlayableMedia media, CancellationToken token) => Task.FromResult(1);
        public Task<int> GetQueueCountAsync(string player, CancellationToken token) => Task.FromResult(0);
        public Task PowerOnAsync(string player, CancellationToken token) => throw new InvalidOperationException("Unexpected power change");
        public Task LoadAsync(string player, PlayableMedia media, CancellationToken token) { Commands.Add("load"); return Task.CompletedTask; }
        public Task AddAsync(string player, PlayableMedia media, CancellationToken token) { Commands.Add("add"); return Task.CompletedTask; }
        public Task InsertAsync(string player, PlayableMedia media, CancellationToken token) { Commands.Add("insert"); return Task.CompletedTask; }
        public Task ClearAsync(string player, CancellationToken token) => throw new InvalidOperationException("Unexpected clear");
    }
}
