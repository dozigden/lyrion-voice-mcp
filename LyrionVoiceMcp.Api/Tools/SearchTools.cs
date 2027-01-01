using System.Diagnostics;
using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Contracts;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LyrionVoiceMcp.Api.Tools;

[McpServerToolType]
public sealed class SearchTools(ISearchService searchService)
{
    [McpServerTool(
        Name = "search",
        Title = McpPrompts.Search.Title,
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = true,
        UseStructuredContent = true,
        OutputSchemaType = typeof(SearchResponse))]
    [McpPrompt(McpPrompts.Search.Description)]
    public async Task<CallToolResult> SearchAsync(
        [McpPrompt(McpPrompts.Search.Name)] string? name = null,
        [McpPrompt(McpPrompts.Search.Genre)] string? genre = null,
        [McpPrompt(McpPrompts.Search.FromYear)] int? fromYear = null,
        [McpPrompt(McpPrompts.Search.ToYear)] int? toYear = null,
        [McpPrompt(McpPrompts.Search.Rating)] decimal? rating = null,
        [McpPrompt(McpPrompts.Search.RatingMatch)] string? ratingMatch = null,
        [McpPrompt(McpPrompts.Search.Provider)] string? provider = null,
        CancellationToken cancellationToken = default)
    {
        var constraint = CreateRatingConstraint(rating, ratingMatch);
        if (constraint.Error is not null)
        {
            return ErrorResult(constraint.Error);
        }

        try
        {
            var criteria = new SearchCriteria(name, constraint.Value, genre, fromYear, toYear, provider);
            var outcome = await searchService.SearchAsync(criteria, cancellationToken);
            return outcome switch
            {
                SearchSucceeded succeeded => SuccessResult(MapResponse(
                    succeeded.Results,
                    succeeded.TopTracks,
                    succeeded.ExactArtistMatch, succeeded.ProviderDisplayName, criteria.UsesLocalSearch)),
                SearchRejected rejected => ErrorResult(rejected.Message),
                _ => throw new UnreachableException(
                    $"Unsupported search outcome {outcome.GetType().Name}.")
            };
        }
        catch (LmsRequestException exception)
        {
            return ErrorResult(exception.Message);
        }
    }

    private static CallToolResult SuccessResult(SearchResponse response)
    {
        var structuredContent = McpToolJson.Serialize(response);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = structuredContent.GetRawText() }],
            StructuredContent = structuredContent
        };
    }

    private static CallToolResult ErrorResult(string message) =>
        new()
        {
            Content = [new TextContentBlock { Text = message }],
            IsError = true
        };

    private static SearchResponse MapResponse(
        IReadOnlyList<SearchCandidateResult> candidates,
        IReadOnlyList<SearchCandidateResult> topTracks,
        ExactArtistMatchResult? exactArtistMatch, string? providerDisplayName, bool local) =>
        new(
            providerDisplayName is null ? McpPrompts.ForAgent(McpPrompts.Search.ResultGuidance) : McpPrompts.Search.ProviderResultGuidance(providerDisplayName),
            exactArtistMatch is null
                ? null
                : new SearchExactArtistMatch(
                    exactArtistMatch.Name,
                    exactArtistMatch.DiscographyAlbumCount,
                    exactArtistMatch.DiscographyReference),
            candidates
                .Where(candidate => candidate.Kind == MediaEntityKind.Artist)
                .Select(candidate => new SearchArtist(
                    candidate.Title,
                    candidate.Reference))
                .ToArray(),
            candidates
                .Where(candidate => candidate.Kind == MediaEntityKind.Album)
                .Select(candidate => new SearchAlbum(
                    candidate.Title,
                    candidate.Artist,
                    candidate.Reference,
                    candidate.Reference))
                .ToArray(),
            topTracks.Select(MapTrack).ToArray(),
            candidates
                .Where(candidate => candidate.Kind == MediaEntityKind.Track)
                .Select(MapTrack)
                .ToArray(),
            candidates
                .Where(candidate => candidate.Kind == MediaEntityKind.Playlist)
                .Select(candidate => new SearchPlaylist(
                    candidate.Title,
                    candidate.Reference,
                    candidate.Reference))
                .ToArray(),
            local ? [] : candidates.Where(candidate => candidate.Kind == MediaEntityKind.Programme)
                .Select(candidate => new SearchProgramme(candidate.Title, candidate.Detail, candidate.Reference)).ToArray(),
            candidates.Where(candidate => candidate.Kind == MediaEntityKind.Episode)
                .Select(candidate => new SearchEpisode(candidate.Title, candidate.Detail, candidate.Reference)).ToArray(),
            local ? Providers.BbcSounds.BbcSoundsSearchMapper.MapSubscriptions(candidates) : [],
            Providers.BbcSounds.BbcSoundsSearchMapper.MapStations(candidates));

    private static SearchTrack MapTrack(SearchCandidateResult candidate) =>
        new(
            candidate.Title,
            candidate.Artist,
            candidate.Album,
            candidate.ProviderId is null ? candidate.NativeRating / 20m : null,
            candidate.Reference);

    private static (RatingSearchConstraint? Value, string? Error) CreateRatingConstraint(
        decimal? rating,
        string? ratingMatch)
    {
        if (rating is null && ratingMatch is null)
        {
            return (null, null);
        }

        if (rating is null || ratingMatch is null)
        {
            return (null, "rating and ratingMatch must be supplied together.");
        }

        var match = ratingMatch switch
        {
            "exact" => RatingMatchMode.Exact,
            "at_least" => RatingMatchMode.AtLeast,
            _ => (RatingMatchMode?)null
        };
        if (match is null)
        {
            return (null, "ratingMatch must be exact or at_least.");
        }

        if (rating is < 0 or > 5)
        {
            return (null, "rating must be from 0 to 5.");
        }

        return (new RatingSearchConstraint(rating.Value, match.Value), null);
    }
}
