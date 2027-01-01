using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Abstractions.Providers.BbcSounds;
using LyrionVoiceMcp.Lms.Providers.BbcSounds;

namespace LyrionVoiceMcp.Lms.Tests.Providers.BbcSounds;

public sealed class BbcSoundsReadOnlyIntegrationTests
{
    public static bool IsConfigured => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("LVM_BBC_READONLY_INTEGRATION_URL"));

    [Fact(Skip = "Requires an explicitly configured read-only LMS.", SkipUnless = nameof(IsConfigured))]
    [Trait("Category", "Integration")]
    public async Task SearchShouldResolveProgrammeAndEpisodeReferences()
    {
        var settings = LmsConnectionSettings.FromValues("readonly-integration",
            Environment.GetEnvironmentVariable("LVM_BBC_READONLY_INTEGRATION_URL"), "30");
        using var http = new HttpClient { Timeout = settings.RequestTimeout };
        var rpc = new LmsJsonRpcClient(settings, http);
        var client = new BbcSoundsClient(new BbcSoundsMenuClient(rpc), rpc);
        var token = TestContext.Current.CancellationToken;
        var results = await client.SearchAsync("science", token);
        var programme = results.FirstOrDefault(x => x.Identity.Kind == MediaEntityKind.Programme);
        var episode = results.FirstOrDefault(x => x.Identity.Kind == MediaEntityKind.Episode);
        Assert.True(programme?.BrowseTarget is BbcBrowseTarget, "Expected a browsable programme.");
        Assert.True(episode?.MediaTarget is BbcEpisodeTarget, "Expected a playable episode.");
        var page = await client.BrowseEpisodesAsync((BbcBrowseTarget)programme!.BrowseTarget!, token);
        Assert.True(page.Episodes.Count > 0, "Expected programme episodes.");
        Assert.True(await client.IsAvailableAsync((BbcEpisodeTarget)episode!.MediaTarget!, token),
            "The episode should resolve on a fresh search.");
    }

    [Fact(Skip = "Requires an explicitly configured read-only LMS.", SkipUnless = nameof(IsConfigured))]
    [Trait("Category", "Integration")]
    public async Task ConfiguredPluginShouldExposeSubscriptionsEpisodesAndStations()
    {
        var settings = LmsConnectionSettings.FromValues("readonly-integration",
            Environment.GetEnvironmentVariable("LVM_BBC_READONLY_INTEGRATION_URL"), "30");
        using var http = new HttpClient { Timeout = settings.RequestTimeout };
        var rpc = new LmsJsonRpcClient(settings, http);
        var client = new BbcSoundsClient(new BbcSoundsMenuClient(rpc), rpc);

        var subscriptions = await client.ReadSubscriptionsAsync(TestContext.Current.CancellationToken);
        Assert.True(subscriptions.Available, "The integration environment must have the plugin configured.");
        if (subscriptions.Shows.Count > 0)
        {
            var page = await client.BrowseEpisodesAsync(new BbcBrowseTarget(subscriptions.Shows[0].Id), TestContext.Current.CancellationToken);
            Assert.True(page.Episodes.All(episode => !string.IsNullOrWhiteSpace(episode.Id)
                && !string.IsNullOrWhiteSpace(episode.Title) && episode.AudioUrl.StartsWith("sounds://", StringComparison.Ordinal)),
                "Episode entries must expose provider-owned audio references.");
        }
        var stations = await client.ReadStationsAsync(TestContext.Current.CancellationToken);
        Assert.True(stations.Available, "The integration environment must expose BBC Sounds station discovery.");
        if (stations.Stations.Count > 0)
        {
            var menu = await client.BrowseStationAsync(stations.Stations[0].Id, TestContext.Current.CancellationToken);
            Assert.True(menu.All(item => !string.IsNullOrWhiteSpace(item.Title)),
                "Station menus must expose titled provider items.");
        }
    }
}
