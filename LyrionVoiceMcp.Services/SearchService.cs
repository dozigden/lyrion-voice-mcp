using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using LyrionVoiceMcp.Abstractions;
using LyrionVoiceMcp.Abstractions.Providers;
using Microsoft.Extensions.Logging;

namespace LyrionVoiceMcp.Services;

internal sealed partial class SearchService(
    ICatalogueSearchResolver catalogueSearch,
    ICatalogueArtistTrackResolver artistTracks,
    ICatalogueTrackResolver tracks,
    ICatalogueAlbumResolver albums,
    ICatalogueArtistAlbumResolver artistAlbums,
    ILmsPlaylistSearchClient playlistSearch,
    ISearchResultReferenceCodec referenceCodec,
    IBrowseReferenceCodec browseReferenceCodec,
    SearchCandidateSelector candidateSelector,
    SearchObservationRecorder observationRecorder,
    TimeProvider timeProvider,
    ICatalogueSearchAvailabilityService searchAvailability,
    ILogger<SearchService> logger,
    Providers.OnlineProviderDirectory onlineProviders,
    IEnumerable<IProviderSearchSource>? providers = null) : ISearchService
{
    public Task<SearchOutcome> SearchAsync(
        string query,
        CancellationToken cancellationToken) =>
        SearchAsync(new SearchCriteria(query), cancellationToken);

    public async Task<SearchOutcome> SearchAsync(
        SearchCriteria criteria,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        if (criteria.Query?.Length > SearchQueryPolicy.MaximumLength)
        {
            return new SearchRejected(
                SearchRejectionReason.InvalidQuery,
                $"The search name must contain no more than {SearchQueryPolicy.MaximumLength} characters.");
        }

        if (criteria.Genre?.Length > SearchQueryPolicy.MaximumLength)
        {
            return new SearchRejected(
                SearchRejectionReason.InvalidQuery,
                $"The genre must contain no more than {SearchQueryPolicy.MaximumLength} characters.");
        }

        var query = string.IsNullOrWhiteSpace(criteria.Query) ? null : criteria.Query.Trim();
        var genre = SearchConstraintPolicy.NormaliseGenre(criteria.Genre);
        var yearValidation = SearchConstraintPolicy.NormaliseYearRange(
            criteria.FromYear,
            criteria.ToYear,
            timeProvider.GetUtcNow().Year);
        if (yearValidation.Error is not null)
        {
            return new SearchRejected(SearchRejectionReason.InvalidQuery, yearValidation.Error);
        }

        var yearRange = yearValidation.Value;
        var normalisedQuery = query ?? string.Empty;
        var tokenCount = SearchQueryPolicy.CountNormalisedTokens(normalisedQuery);
        if (query is not null && tokenCount == 0)
        {
            return new SearchRejected(
                SearchRejectionReason.InvalidQuery,
                "The search name must include media-name text; '*' is not a wildcard. Omit name for broad or filtered track discovery.");
        }

        if (query is not null && tokenCount > SearchQueryPolicy.MaximumTokenCount)
        {
            return new SearchRejected(
                SearchRejectionReason.InvalidQuery,
                $"The search name must contain no more than {SearchQueryPolicy.MaximumTokenCount} words.");
        }

        if (query is not null && RatingSyntax().IsMatch(normalisedQuery))
        {
            return new SearchRejected(
                SearchRejectionReason.InvalidQuery,
                "The name must contain media-name text only. Put the numeric rating in rating and use ratingMatch exact or at_least; for example, name \"Copper Lines\", rating 5, ratingMatch \"exact\".");
        }

        if (criteria.RatingConstraint is { } ratingConstraint
            && (ratingConstraint.Rating is < 0 or > 5
                || !Enum.IsDefined(ratingConstraint.Match)))
        {
            return new SearchRejected(
                SearchRejectionReason.InvalidQuery,
                "The rating must be from 0 to 5 and ratingMatch must be exact or at_least.");
        }

        if (!criteria.UsesLocalSearch)
        {
            var source = onlineProviders.FindSearchSource(criteria.Provider!);
            if (source is null)
            {
                var configured = onlineProviders.GetConfiguredSearchSources();
                var choices = string.Join(", ", configured.Select(provider => provider.Id).Prepend("local"));
                return new SearchRejected(SearchRejectionReason.InvalidQuery, $"Unknown search provider. Available choices: {choices}.");
            }
            if (query is null || genre is not null || yearRange is not null || criteria.RatingConstraint is not null)
                return new SearchRejected(SearchRejectionReason.InvalidQuery, $"Search with provider {source.ProviderId} requires a media name and supports name-only search.");
            return await SearchProviderAsync(source, criteria.Query!, query, cancellationToken);
        }

        var trackConstraint = new CatalogueTrackSearchConstraint(
            criteria.RatingConstraint,
            SearchConstraintPolicy.GenreKey(genre),
            yearRange?.FromYear,
            yearRange?.ToYear);
        var catalogueConstraint = CatalogueSearchConstraint.ForRequest(trackConstraint);
        var albumConstraint = catalogueConstraint.AlbumConstraint;
        var hasTrackConstraint = HasTrackConstraint(trackConstraint);
        var hasGenreOrYearConstraint = trackConstraint.GenreKey is not null
            || trackConstraint.FromYear is not null;
        var interpretation = query is not null
            ? SearchObservationInterpretation.Named
            : hasTrackConstraint
                ? SearchObservationInterpretation.NameFreeFiltered
                : SearchObservationInterpretation.BroadDiscovery;

        var observation = observationRecorder.Begin(
            criteria.Query ?? string.Empty,
            normalisedQuery,
            catalogueSearch.Descriptor,
            criteria.RatingConstraint,
            genre,
            yearRange,
            interpretation,
            albumConstraint is not null);
        var stopwatch = Stopwatch.StartNew();
        if (query is null)
        {
            return await SearchWithoutNameAsync(
                observation,
                trackConstraint,
                albumConstraint,
                stopwatch,
                cancellationToken);
        }

        var unconstrainedCatalogueTask = ObserveCatalogueSearchAsync(
            "search:unconstrained",
            normalisedQuery,
            null,
            cancellationToken);
        var catalogueTask = !hasTrackConstraint
            ? unconstrainedCatalogueTask
            : ObserveCatalogueSearchAsync(
                hasGenreOrYearConstraint
                    ? "search:requested-constraints"
                    : "search:requested-rating",
                normalisedQuery,
                catalogueConstraint,
                cancellationToken);
        var topTrackConstraint = TopTrackConstraint(trackConstraint);
        var topCatalogueTask = topTrackConstraint is null
            ? null
            : topTrackConstraint == trackConstraint
                ? catalogueTask
                : ObserveCatalogueSearchAsync(
                    hasGenreOrYearConstraint
                        ? "search:top-constraints"
                        : "search:top-rating",
                    normalisedQuery,
                    new CatalogueSearchConstraint(topTrackConstraint),
                    cancellationToken);
        var playlistTask = !hasTrackConstraint
            ? playlistSearch.SearchPlaylistsAsync(normalisedQuery, cancellationToken)
            : null;
        var catalogueTasks = new List<Task<ObservedCatalogueSearch>>
        {
            unconstrainedCatalogueTask
        };
        if (!ReferenceEquals(catalogueTask, unconstrainedCatalogueTask))
        {
            catalogueTasks.Add(catalogueTask);
        }

        if (topCatalogueTask is not null
            && !catalogueTasks.Any(task => ReferenceEquals(task, topCatalogueTask)))
        {
            catalogueTasks.Add(topCatalogueTask);
        }

        CatalogueSearchResponse? catalogueResponse;
        CatalogueSearchResponse? unconstrainedCatalogueResponse;
        CatalogueSearchResponse? topCatalogueResponse;
        LmsSearchResponse? playlistResponse = null;
        Exception? playlistFailure = null;
        var catalogueSearches = await Task.WhenAll(catalogueTasks);
        var catalogueRequests = catalogueSearches
            .Select(search => search.Request)
            .ToList();
        var catalogueFailure = catalogueSearches
            .Select(search => search.Failure)
            .FirstOrDefault(failure => failure is not null);
        unconstrainedCatalogueResponse = (await unconstrainedCatalogueTask).Response;
        catalogueResponse = (await catalogueTask).Response;
        topCatalogueResponse = topCatalogueTask is null
            ? null
            : (await topCatalogueTask).Response;

        try
        {
            if (playlistTask is not null)
            {
                playlistResponse = await playlistTask;
            }
        }
        catch (LmsSearchFailedException exception)
        {
            playlistFailure = exception;
            playlistResponse = exception.Response;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            playlistFailure = exception;
        }

        if (catalogueFailure is not null)
        {
            stopwatch.Stop();
            return await HandleCatalogueFailureAsync(
                observation,
                catalogueRequests,
                catalogueFailure,
                stopwatch.ElapsedMilliseconds,
                playlistResponse,
                cancellationToken);
        }

        var catalogueCandidates = !hasTrackConstraint
            ? catalogueResponse!.Candidates
            : catalogueResponse!.Candidates
                .Where(candidate =>
                    candidate.Identity.Kind == MediaEntityKind.Track
                    || (albumConstraint is not null
                        && candidate.Identity.Kind == MediaEntityKind.Album))
                .ToArray();
        var exactArtist = ExactArtist(unconstrainedCatalogueResponse!.Candidates);
        var exactAlbumIdentities = exactArtist is null
            ? new HashSet<MediaIdentity>()
            : unconstrainedCatalogueResponse.Candidates
                .Where(candidate =>
                    candidate.Identity.Kind == MediaEntityKind.Album
                    && candidate.IsExactTitleMatch
                    && string.Equals(
                        candidate.CanonicalAlbumArtistId,
                        exactArtist.Identity.Id,
                        StringComparison.Ordinal))
                .Select(candidate => candidate.Identity)
                .ToHashSet();
        IReadOnlyList<CatalogueSearchCandidate> selectedAlbums;
        IReadOnlyList<CatalogueSearchCandidate> selectedTopTracks;
        IReadOnlyList<CatalogueSearchCandidate> selectedTracks;
        int? discographyAlbumCount = null;
        if (exactArtist is null)
        {
            selectedAlbums = catalogueCandidates
                .Where(candidate => candidate.Identity.Kind == MediaEntityKind.Album)
                .Take(SearchResultPolicy.AlbumLimit)
                .ToArray();
            selectedTopTracks = candidateSelector.Rotate(
                (topCatalogueResponse?.Candidates ?? [])
                    .Where(candidate => candidate.Identity.Kind == MediaEntityKind.Track)
                    .ToArray(),
                SearchResultPolicy.TopTrackLimit,
                TopTrackWeight);
            selectedTracks = SelectRegularTracks(
                catalogueCandidates
                    .Where(candidate => candidate.Identity.Kind == MediaEntityKind.Track)
                    .ToArray(),
                selectedTopTracks);
        }
        else
        {
            var selection = await SelectArtistTracksAsync(
                exactArtist.Identity.Id,
                trackConstraint,
                cancellationToken);
            catalogueRequests.Add(selection.Request);
            if (selection.Failure is not null)
            {
                stopwatch.Stop();
                return await HandleCatalogueFailureAsync(
                    observation,
                    catalogueRequests,
                    selection.Failure,
                    stopwatch.ElapsedMilliseconds,
                    playlistResponse,
                    cancellationToken);
            }

            selectedTopTracks = selection.TopTracks;
            selectedTracks = selection.Tracks;
            if (!hasTrackConstraint || albumConstraint is not null)
            {
                var albumSelection = await SelectArtistAlbumsAsync(
                    exactArtist.Identity.Id,
                    albumConstraint,
                    exactAlbumIdentities,
                    cancellationToken);
                catalogueRequests.Add(albumSelection.Request);
                if (albumSelection.Failure is not null)
                {
                    stopwatch.Stop();
                    return await HandleCatalogueFailureAsync(
                        observation,
                        catalogueRequests,
                        albumSelection.Failure,
                        stopwatch.ElapsedMilliseconds,
                        playlistResponse,
                        cancellationToken);
                }

                selectedAlbums = albumSelection.Albums;
                discographyAlbumCount = albumSelection.CandidateCount;
            }
            else
            {
                selectedAlbums = [];
            }
        }

        var exactArtistCandidate = exactArtist is null
            ? Array.Empty<Candidate>()
            : [ToCandidate(exactArtist, CandidateGroup.ExactArtist)];
        var nonTrackCandidates = catalogueCandidates
            .Where(candidate => exactArtist is null
                && candidate.Identity.Kind == MediaEntityKind.Artist)
            .Take(SearchResultPolicy.ArtistLimit)
            .Concat(selectedAlbums)
            .Select(candidate => ToCandidate(candidate, CandidateGroup.Standard))
            .ToArray();
        var playlistCandidates = (playlistResponse?.Candidates ?? [])
            .Where(candidate => candidate.Identity.Kind == MediaEntityKind.Playlist)
            .Take(SearchResultPolicy.PlaylistLimit)
            .Select(candidate => new Candidate(
                candidate.Identity,
                candidate.Title,
                candidate.Artist,
                candidate.Album))
            .ToArray();
        var providerResults = (providers ?? []).Select(source => Providers.ProviderSearchWork.Read(source, criteria, logger, cancellationToken)).ToArray();
        catalogueRequests.AddRange(providerResults.Select(result => result.Observation));
        var providerCandidates = providerResults.SelectMany(result => result.Candidates)
            .Select(candidate => new Candidate(candidate.Identity, candidate.Title, null, null,
                MatchSignal: candidate.MatchSignal,
                ProviderBrowseTarget: candidate.BrowseTarget,
                ProviderMediaTarget: candidate.MediaTarget));
        var topCandidates = selectedTopTracks
            .Select(candidate => ToCandidate(candidate, CandidateGroup.TopTrack))
            .ToArray();
        var candidates = exactArtistCandidate
            .Concat(nonTrackCandidates)
            .Concat(topCandidates)
            .Concat(selectedTracks.Select(candidate => ToCandidate(candidate, CandidateGroup.Standard)))
            .Concat(playlistCandidates)
            .Concat(providerCandidates)
            .Select((candidate, index) => new SelectedCandidate(
                candidate.Group,
                new SearchCandidateOccurrence(
                    index + 1,
                    Guid.NewGuid().ToString("N"),
                    candidate.Identity,
                    candidate.Title,
                    candidate.Artist,
                    candidate.Album,
                    candidate.NativeRating,
                    candidate.Group == CandidateGroup.ExactArtist,
                    candidate.MatchSignal,
                    candidate.ProviderBrowseTarget,
                    candidate.ProviderMediaTarget)))
            .ToArray();
        var observedCandidates = candidates
            .Select(candidate => candidate.Occurrence)
            .ToArray();
        stopwatch.Stop();

        if (playlistFailure is not null)
        {
            await observationRecorder.RecordPlaylistFailureAsync(
                observation,
                catalogueRequests,
                playlistResponse,
                observedCandidates,
                playlistFailure,
                stopwatch.ElapsedMilliseconds,
                cancellationToken);
            ExceptionDispatchInfo.Capture(playlistFailure).Throw();
            throw new UnreachableException();
        }

        var results = candidates
            .Where(candidate => candidate.Group == CandidateGroup.Standard)
            .Select(candidate => ToResult(candidate.Occurrence))
            .ToArray();
        var topResults = candidates
            .Where(candidate => candidate.Group == CandidateGroup.TopTrack)
            .Select(candidate => ToResult(candidate.Occurrence))
            .ToArray();
        var exactArtistResult = candidates
            .Where(candidate => candidate.Group == CandidateGroup.ExactArtist)
            .Select(candidate => ToExactArtistMatch(
                candidate.Occurrence,
                discographyAlbumCount))
            .SingleOrDefault();
        await observationRecorder.RecordCompletedAsync(
            observation,
            catalogueRequests,
            playlistResponse,
            observedCandidates,
            stopwatch.ElapsedMilliseconds,
            cancellationToken);

        logger.LogInformation(
            "Media search for {Query} resolved exact artist {ExactArtist}, and returned {ArtistCount} artist candidates, {AlbumCount} albums, {TopTrackCount} top tracks, {TrackCount} tracks, and {PlaylistCount} playlists in {ElapsedMilliseconds} ms.",
            normalisedQuery,
            exactArtistResult?.Name,
            results.Count(result => result.Kind == MediaEntityKind.Artist),
            results.Count(result => result.Kind == MediaEntityKind.Album),
            topResults.Length,
            results.Count(result => result.Kind == MediaEntityKind.Track),
            results.Count(result => result.Kind == MediaEntityKind.Playlist),
            stopwatch.ElapsedMilliseconds);
        return new SearchSucceeded(results, topResults, exactArtistResult);
    }

    private async Task<SearchOutcome> SearchWithoutNameAsync(
        SearchObservationContext observation,
        CatalogueTrackSearchConstraint trackConstraint,
        CatalogueAlbumSearchConstraint? albumConstraint,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var isBroadDiscovery = observation.Interpretation
            == SearchObservationInterpretation.BroadDiscovery;
        var trackSelectionTask = SelectNameFreeTracksAsync(
            trackConstraint,
            isBroadDiscovery,
            cancellationToken);
        var albumSelectionTask = albumConstraint is null
            ? null
            : SelectNameFreeAlbumsAsync(albumConstraint, cancellationToken);
        var trackSelection = await trackSelectionTask;
        var albumSelection = albumSelectionTask is null
            ? null
            : await albumSelectionTask;
        IReadOnlyList<LmsSearchRequestObservation> requests = albumSelection is null
            ? [trackSelection.Request]
            : [trackSelection.Request, albumSelection.Request];
        var failure = trackSelection.Failure ?? albumSelection?.Failure;
        if (failure is not null)
        {
            stopwatch.Stop();
            return await HandleCatalogueFailureAsync(
                observation,
                requests,
                failure,
                stopwatch.ElapsedMilliseconds,
                null,
                cancellationToken);
        }

        var candidates = (albumSelection?.Albums ?? [])
            .Select(candidate => ToCandidate(candidate, CandidateGroup.Standard))
            .Concat(trackSelection.TopTracks
                .Select(candidate => ToCandidate(candidate, CandidateGroup.TopTrack))
                .Concat(trackSelection.Tracks.Select(candidate => ToCandidate(
                    candidate,
                    CandidateGroup.Standard))))
            .Select((candidate, index) => new SelectedCandidate(
                candidate.Group,
                new SearchCandidateOccurrence(
                    index + 1,
                    Guid.NewGuid().ToString("N"),
                    candidate.Identity,
                    candidate.Title,
                    candidate.Artist,
                    candidate.Album,
                    candidate.NativeRating,
                    MatchSignal: candidate.MatchSignal)))
            .ToArray();
        var observedCandidates = candidates
            .Select(candidate => candidate.Occurrence)
            .ToArray();
        stopwatch.Stop();
        await observationRecorder.RecordCompletedAsync(
            observation,
            requests,
            null,
            observedCandidates,
            stopwatch.ElapsedMilliseconds,
            cancellationToken);
        var results = candidates
            .Where(candidate => candidate.Group == CandidateGroup.Standard)
            .Select(candidate => ToResult(candidate.Occurrence))
            .ToArray();
        var topResults = candidates
            .Where(candidate => candidate.Group == CandidateGroup.TopTrack)
            .Select(candidate => ToResult(candidate.Occurrence))
            .ToArray();

        logger.LogInformation(
            "Name-free {Interpretation} media search returned {AlbumCount} albums, {TopTrackCount} top tracks, and {TrackCount} tracks in {ElapsedMilliseconds} ms.",
            isBroadDiscovery ? "broad" : "filtered",
            results.Count(result => result.Kind == MediaEntityKind.Album),
            topResults.Length,
            results.Count(result => result.Kind == MediaEntityKind.Track),
            stopwatch.ElapsedMilliseconds);
        return new SearchSucceeded(results, topResults);
    }

    private static CatalogueTrackSearchConstraint? TopTrackConstraint(
        CatalogueTrackSearchConstraint constraint)
    {
        var topRating = constraint.RatingConstraint switch
        {
            null => new RatingSearchConstraint(4, RatingMatchMode.AtLeast),
            { Match: RatingMatchMode.Exact, Rating: < 4 } => null,
            { Match: RatingMatchMode.Exact } exact => exact,
            { Match: RatingMatchMode.AtLeast, Rating: >= 4 } minimum => minimum,
            { Match: RatingMatchMode.AtLeast } => new RatingSearchConstraint(
                4,
                RatingMatchMode.AtLeast),
            _ => null
        };
        return topRating is null
            ? null
            : constraint with { RatingConstraint = topRating };
    }

    private static bool HasTrackConstraint(CatalogueTrackSearchConstraint constraint) =>
        constraint.RatingConstraint is not null
        || constraint.GenreKey is not null
        || constraint.FromYear is not null
        || constraint.ToYear is not null;

    private static CatalogueSearchCandidate? ExactArtist(
        IReadOnlyList<CatalogueSearchCandidate> catalogueCandidates)
    {
        var artists = catalogueCandidates
            .Where(candidate =>
                candidate.Identity.Kind == MediaEntityKind.Artist
                && candidate.IsExactTitleMatch)
            .Take(2)
            .ToArray();
        if (artists.Length != 1)
        {
            return null;
        }

        var artist = artists[0];
        var hasConflictingExactMedia = catalogueCandidates.Any(candidate =>
            candidate.IsExactTitleMatch
            && (candidate.Identity.Kind == MediaEntityKind.Track
                || (candidate.Identity.Kind == MediaEntityKind.Album
                    && !string.Equals(
                        candidate.CanonicalAlbumArtistId,
                        artist.Identity.Id,
                        StringComparison.Ordinal))));
        return hasConflictingExactMedia ? null : artist;
    }

    private IReadOnlyList<CatalogueSearchCandidate> SelectRegularTracks(
        IReadOnlyCollection<CatalogueSearchCandidate> candidates,
        IReadOnlyCollection<CatalogueSearchCandidate> topTracks)
    {
        var topIdentities = topTracks
            .Select(candidate => candidate.Identity)
            .ToHashSet();
        return candidateSelector.Rotate(candidates, SearchResultPolicy.PreparedTrackLimit)
            .Where(candidate => !topIdentities.Contains(candidate.Identity))
            .Take(SearchResultPolicy.TrackLimit)
            .ToArray();
    }

    private async Task<ArtistTrackSelection> SelectArtistTracksAsync(
        string artistId,
        CatalogueTrackSearchConstraint constraint,
        CancellationToken cancellationToken)
    {
        var effectiveConstraint = HasTrackConstraint(constraint) ? constraint : null;
        return await SelectTracksAsync(
            artistTracks.ReadArtistTracksAsync(
                artistId,
                effectiveConstraint,
                cancellationToken),
            "catalogue-artist-tracks",
            "artist-tracks",
            cancellationToken);
    }

    private async Task<ArtistTrackSelection> SelectNameFreeTracksAsync(
        CatalogueTrackSearchConstraint constraint,
        bool isBroadDiscovery,
        CancellationToken cancellationToken) =>
        await SelectTracksAsync(
            tracks.ReadTracksAsync(constraint, cancellationToken),
            isBroadDiscovery ? "catalogue-broad-tracks" : "catalogue-filtered-tracks",
            isBroadDiscovery ? "broad-tracks" : "filtered-tracks",
            cancellationToken);

    private async Task<ArtistTrackSelection> SelectTracksAsync(
        IAsyncEnumerable<CatalogueSearchCandidate> candidates,
        string source,
        string command,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var observedCount = 0;
        var regularReservoir = candidateSelector.CreateReservoir(
            SearchResultPolicy.ArtistTrackReservoirLimit);
        var topReservoir = candidateSelector.CreateReservoir(
            SearchResultPolicy.ArtistTrackReservoirLimit);
        try
        {
            await foreach (var candidate in candidates.WithCancellation(cancellationToken))
            {
                observedCount++;
                regularReservoir.Consider(candidate);
                if (candidate.NativeRating >= 80)
                {
                    topReservoir.Consider(candidate);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            stopwatch.Stop();
            return new ArtistTrackSelection(
                [],
                [],
                CatalogueRequest(
                    source,
                    command,
                    LmsSearchRequestStatus.Failed,
                    exception.Message,
                    stopwatch.ElapsedMilliseconds,
                    observedCount),
                exception);
        }

        stopwatch.Stop();
        var topTracks = candidateSelector.Rotate(
            topReservoir.Candidates,
            SearchResultPolicy.TopTrackLimit,
            TopTrackWeight);
        return new ArtistTrackSelection(
            topTracks,
            SelectRegularTracks(regularReservoir.Candidates, topTracks),
            CatalogueRequest(
                source,
                command,
                LmsSearchRequestStatus.Completed,
                null,
                stopwatch.ElapsedMilliseconds,
                observedCount),
            null);
    }

    private async Task<AlbumSelection> SelectArtistAlbumsAsync(
        string artistId,
        CatalogueAlbumSearchConstraint? constraint,
        IReadOnlySet<MediaIdentity> exactAlbumIdentities,
        CancellationToken cancellationToken) =>
        await SelectAlbumsAsync(
            artistAlbums.ReadArtistAlbumsAsync(
                artistId,
                constraint,
                cancellationToken),
            "catalogue-artist-albums",
            "artist-albums",
            exactAlbumIdentities,
            cancellationToken);

    private async Task<AlbumSelection> SelectNameFreeAlbumsAsync(
        CatalogueAlbumSearchConstraint constraint,
        CancellationToken cancellationToken) =>
        await SelectAlbumsAsync(
            albums.ReadAlbumsAsync(constraint, cancellationToken),
            "catalogue-filtered-albums",
            "filtered-albums",
            new HashSet<MediaIdentity>(),
            cancellationToken);

    private async Task<AlbumSelection> SelectAlbumsAsync(
        IAsyncEnumerable<CatalogueSearchCandidate> candidates,
        string source,
        string command,
        IReadOnlySet<MediaIdentity> pinnedIdentities,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var observedCount = 0;
        var reservoir = candidateSelector.CreateReservoir(
            SearchResultPolicy.AlbumReservoirLimit);
        var pinned = new List<CatalogueSearchCandidate>();
        var pinnedIdentitySet = new HashSet<MediaIdentity>();
        try
        {
            await foreach (var candidate in candidates.WithCancellation(cancellationToken))
            {
                observedCount++;
                if (pinnedIdentities.Contains(candidate.Identity))
                {
                    if (pinnedIdentitySet.Add(candidate.Identity))
                    {
                        pinned.Add(candidate);
                    }
                }
                else
                {
                    reservoir.Consider(candidate);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            stopwatch.Stop();
            return new AlbumSelection(
                [],
                observedCount,
                CatalogueRequest(
                    source,
                    command,
                    LmsSearchRequestStatus.Failed,
                    exception.Message,
                    stopwatch.ElapsedMilliseconds,
                    observedCount),
                exception);
        }

        stopwatch.Stop();
        var pinnedCandidates = pinned
            .Take(SearchResultPolicy.AlbumLimit)
            .ToArray();
        var variedCandidates = candidateSelector.Rotate(
            reservoir.Candidates,
            SearchResultPolicy.AlbumLimit - pinnedCandidates.Length);
        return new AlbumSelection(
            pinnedCandidates.Concat(variedCandidates).ToArray(),
            observedCount,
            CatalogueRequest(
                source,
                command,
                LmsSearchRequestStatus.Completed,
                null,
                stopwatch.ElapsedMilliseconds,
                observedCount),
            null);
    }

    private async Task<ObservedCatalogueSearch> ObserveCatalogueSearchAsync(
        string command,
        string query,
        CatalogueSearchConstraint? constraint,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var response = await catalogueSearch.SearchAsync(
                query,
                constraint,
                cancellationToken);
            stopwatch.Stop();
            return new ObservedCatalogueSearch(
                response,
                CatalogueRequest(
                    "catalogue-index",
                    command,
                    LmsSearchRequestStatus.Completed,
                    null,
                    stopwatch.ElapsedMilliseconds,
                    response.Candidates.Count),
                null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            stopwatch.Stop();
            return new ObservedCatalogueSearch(
                null,
                CatalogueRequest(
                    "catalogue-index",
                    command,
                    LmsSearchRequestStatus.Failed,
                    exception.Message,
                    stopwatch.ElapsedMilliseconds,
                    0),
                exception);
        }
    }

    private async Task<SearchOutcome> HandleCatalogueFailureAsync(
        SearchObservationContext observation,
        IReadOnlyList<LmsSearchRequestObservation> catalogueRequests,
        Exception failure,
        long elapsedMilliseconds,
        LmsSearchResponse? playlistResponse,
        CancellationToken cancellationToken)
    {
        await observationRecorder.RecordCatalogueFailureAsync(
            observation,
            catalogueRequests,
            failure,
            elapsedMilliseconds,
            playlistResponse,
            cancellationToken);
        if (failure is CatalogueSearchUnavailableException)
        {
            return new SearchRejected(
                SearchRejectionReason.SearchUnavailable,
                await searchAvailability.DescribeUnavailableAsync(
                    failure.Message,
                    cancellationToken));
        }

        ExceptionDispatchInfo.Capture(failure).Throw();
        throw new UnreachableException();
    }

    private async Task<SearchOutcome> SearchProviderAsync(IExplicitSearchSource source, string original, string query, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var observation = observationRecorder.Begin(original, query, new SearchResolverDescriptor(source.ProviderId, "1"))
            with { Provider = source.ProviderId };
        try
        {
            var provider = onlineProviders.Status(source);
            if (provider.Status != ProviderConfigurationStatus.Configured)
            {
                var reason = provider.Status switch
                {
                    ProviderConfigurationStatus.NotInstalled => $"The {provider.DisplayName} plugin is not installed.",
                    ProviderConfigurationStatus.NotConfigured => $"Configure the {provider.DisplayName} account in LMS before searching.",
                    _ => provider.Failure ?? $"Could not confirm whether {provider.DisplayName} is configured. Refresh online providers in the System overview."
                };
                throw new LmsRequestException(reason);
            }
            var matches = await source.SearchAsync(query, cancellationToken);
            var candidates = matches.Select((match, i) => new SearchCandidateOccurrence(i + 1, Guid.NewGuid().ToString("N"),
                match.Identity, match.Title, match.Artist, match.Album, MatchSignal: match.MatchSignal,
                ProviderBrowseTarget: match.BrowseTarget, ProviderMediaTarget: match.MediaTarget, Detail: match.Detail)).ToArray();
            var request = CatalogueRequest(source.ProviderId, "search", LmsSearchRequestStatus.Completed, null, watch.ElapsedMilliseconds, candidates.Length);
            await observationRecorder.RecordCompletedAsync(observation, [request], null, candidates, watch.ElapsedMilliseconds, cancellationToken);
            return new SearchSucceeded(candidates.Select(ToResult).ToArray(), [], ProviderDisplayName: provider.DisplayName);
        }
        catch (LmsRequestException ex)
        {
            var request = CatalogueRequest(source.ProviderId, "search", LmsSearchRequestStatus.Failed, ex.Message, watch.ElapsedMilliseconds, 0);
            await observationRecorder.RecordCatalogueFailureAsync(observation, [request], ex, watch.ElapsedMilliseconds, null, cancellationToken);
            return new SearchRejected(SearchRejectionReason.SearchUnavailable, ex.Message);
        }
    }

    private static LmsSearchRequestObservation CatalogueRequest(
        string source,
        string command,
        LmsSearchRequestStatus status,
        string? failureMessage,
        long durationMilliseconds,
        int resultCount) =>
        new(
            source,
            command,
            status,
            failureMessage,
            durationMilliseconds,
            resultCount);

    private static double TopTrackWeight(CatalogueSearchCandidate candidate) =>
        1 + Math.Max(0, candidate.NativeRating - 80) / 10d;

    private Candidate ToCandidate(
        CatalogueSearchCandidate candidate,
        CandidateGroup group) =>
        new(
            candidate.Identity,
            candidate.Title,
            candidate.Artist,
            candidate.Album,
            candidate.NativeRating,
            group,
            candidate.MatchSignal);

    private SearchCandidateResult ToResult(SearchCandidateOccurrence candidate) =>
        new(
            referenceCodec.Encode(new SearchResultReferenceValue(
                candidate.CorrelationId,
                candidate.Identity,
                DisplayMetadata(candidate),
                candidate.ProviderBrowseTarget,
                candidate.ProviderMediaTarget)),
            candidate.Identity.Kind,
            candidate.Title,
            candidate.Artist,
            candidate.Album,
            candidate.NativeRating,
            candidate.Identity.ProviderId,
            candidate.Detail);

    private ExactArtistMatchResult ToExactArtistMatch(
        SearchCandidateOccurrence candidate,
        int? discographyAlbumCount) => new(
            candidate.Title,
            discographyAlbumCount,
            browseReferenceCodec.Encode(new BrowseReferenceValue(
                new BrowseTarget(
                    BrowseTargetKind.AlbumArtistAlbums,
                    candidate.Identity.Id,
                    0),
                null,
                candidate.CorrelationId,
                DisplayMetadata(candidate))));

    private static ReferenceDisplayMetadata DisplayMetadata(
        SearchCandidateOccurrence candidate) => new(
        candidate.Identity.Kind switch
        {
            MediaEntityKind.Artist => ReferenceDisplayKind.Artist,
            MediaEntityKind.Album => ReferenceDisplayKind.Album,
            MediaEntityKind.Playlist => ReferenceDisplayKind.Playlist,
            MediaEntityKind.Track => ReferenceDisplayKind.Track,
            MediaEntityKind.Programme => ReferenceDisplayKind.Programme,
            MediaEntityKind.Episode => ReferenceDisplayKind.Episode,
            MediaEntityKind.Station => ReferenceDisplayKind.Station,
            _ => throw new InvalidOperationException(
                $"Unsupported search media kind {candidate.Identity.Kind}.")
        },
        candidate.Title,
        candidate.Artist,
        candidate.Album);

    [GeneratedRegex(
        @"(?:\b(?:rating|rated)\s*(?:(?:at\s+least|exactly|of)\s*)?(?::|=)?\s*\d+(?:\.\d+)?(?:\s*(?:\+|/5))?|\b\d+(?:\.\d+)?\s*(?:\+|/5)?\s*(?:star(?:s)?|rating)\b|\b[0-5](?:\.\d+)?\s*\+(?=\s|$))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        100)]
    private static partial Regex RatingSyntax();

    private sealed record Candidate(
        MediaIdentity Identity,
        string Title,
        string? Artist,
        string? Album,
        int NativeRating = 0,
        CandidateGroup Group = CandidateGroup.Standard,
        string? MatchSignal = null,
        ProviderBrowseTarget? ProviderBrowseTarget = null,
        ProviderMediaTarget? ProviderMediaTarget = null);

    private sealed record SelectedCandidate(
        CandidateGroup Group,
        SearchCandidateOccurrence Occurrence);

    private sealed record ObservedCatalogueSearch(
        CatalogueSearchResponse? Response,
        LmsSearchRequestObservation Request,
        Exception? Failure);

    private sealed record ArtistTrackSelection(
        IReadOnlyList<CatalogueSearchCandidate> TopTracks,
        IReadOnlyList<CatalogueSearchCandidate> Tracks,
        LmsSearchRequestObservation Request,
        Exception? Failure);

    private sealed record AlbumSelection(
        IReadOnlyList<CatalogueSearchCandidate> Albums,
        int CandidateCount,
        LmsSearchRequestObservation Request,
        Exception? Failure);

    private enum CandidateGroup
    {
        ExactArtist,
        Standard,
        TopTrack
    }
}
