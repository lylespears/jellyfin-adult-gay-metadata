using System.Net;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.MovieMetadata;

public abstract class MovieProvider(string name, FilmCatalog catalog, Func<bool> isEnabled, Func<string, string?>? savedActorId = null)
    : IRemoteMetadataProvider<Movie, MovieInfo>, IDisposable
{
    public string Name => name;
    protected bool Enabled => isEnabled();

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
    {
        var review = searchInfo as ReviewMovieInfo;
        if (!Enabled) return [];
        if (!catalog.SupportsLookup(searchInfo))
        {
            if (review is not null) review.Status = "Unsupported";
            return [];
        }
        // Jellyfin catches provider exceptions and returns an empty result list.
        if (review is not null) review.Status = "Incomplete";

        var id = searchInfo.GetProviderId(Name);
        if (!string.IsNullOrWhiteSpace(id))
        {
            var matches = await catalog.IdentifyByIdAsync(id.Trim(), cancellationToken);
            if (!Enabled) return [];
            review?.Record(matches);
            return matches.Select(ToSearchResult).ToArray();
        }

        var matchesByText = await FindMatchesAsync(searchInfo, cancellationToken);
        if (!Enabled) return [];
        review?.Record(matchesByText.Ranked, matchesByText.IsComplete);
        var duplicates = matchesByText.Ranked.GroupBy(f => (FilmTitle.Normalize(f.Title), f.Year))
            .Where(group => group.Count() > 1).SelectMany(group => group).Select(f => f.Id).ToHashSet();
        return matchesByText.Ranked.Select(f =>
        {
            var result = ToSearchResult(f);
            if (matchesByText.FromExternalId && !searchInfo.IsAutomated)
            {
                foreach (var key in new[] { "Tmdb", "Imdb" })
                    if (searchInfo.GetProviderId(key) is { Length: > 0 } reference)
                        result.SetProviderId(key, reference);
            }
            if (duplicates.Contains(f.Id))
            {
                var details = f.Studios.Take(1).Concat(f.Cast.Take(2)).Append(f.Id);
                result.Name += " (" + string.Join(" · ", details) + ")";
            }
            return result;
        }).ToArray();
    }

    public async Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
    {
        if (!Enabled || !catalog.SupportsLookup(info))
            return new();

        var id = info.GetProviderId(Name);
        Film? film;
        bool linkOnly;
        if (!string.IsNullOrWhiteSpace(id))
        {
            film = await catalog.LookupAsync(id.Trim(), cancellationToken);
            if (film is null) return new();
            var external = await catalog.MatchExternalIdsAsync(info, cancellationToken);
            if (external is not null && external.Id != film.Id) return new();
            linkOnly = external is not null;
        }
        else
        {
            var matches = await FindMatchesAsync(info, cancellationToken);
            linkOnly = matches.FromExternalId;
            film = HasProviderIds(info) && !linkOnly ? null : matches.Automatic;
        }

        if (film is null || !Enabled)
            return new();

        if (linkOnly)
        {
            var linked = new Movie();
            linked.SetProviderId(Name, film.Id);
            return new MetadataResult<Movie> { Item = linked, HasMetadata = true, QueriedById = true };
        }
        var movie = new Movie
        {
            Name = film.Title,
            ProductionYear = film.Year,
            PremiereDate = film.ReleaseDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            Overview = film.Overview,
            Studios = film.Studios.ToArray()
        };
        movie.SetProviderId(Name, film.Id);
        var result = new MetadataResult<Movie> { Item = movie, HasMetadata = true, QueriedById = !string.IsNullOrWhiteSpace(id) };
        foreach (var actor in film.Cast)
        {
            var person = new PersonInfo { Name = actor, Type = PersonKind.Actor };
            // Jellyfin shares people by name across movies. Keep a different saved identity intact.
            if (film.ActorReferences.TryGetValue(actor, out var reference)
                && (savedActorId?.Invoke(actor) is not { Length: > 0 } saved || saved == reference.Id))
            {
                person.SetProviderId(Name, reference.Id);
                person.ImageUrl = reference.ImageUrl;
            }
            result.AddPerson(person);
        }
        foreach (var director in film.Directors)
            result.AddPerson(new PersonInfo { Name = director, Type = PersonKind.Director });
        return result;
    }

    public virtual Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    public void Dispose() => catalog.Dispose();

    private async Task<SearchMatches> FindMatchesAsync(MovieInfo info, CancellationToken token)
    {
        if (HasProviderIds(info))
        {
            var exact = await catalog.MatchExternalIdsAsync(info, token);
            if (exact is not null) return new([exact], exact, FromExternalId: true);
            if (info.IsAutomated) return new([], null);
        }
        return await SmartMatcher.FindAsync(catalog, info, token);
    }

    private static bool HasProviderIds(MovieInfo info) =>
        info.ProviderIds?.Values.Any(value => !string.IsNullOrWhiteSpace(value)) == true;

    private RemoteSearchResult ToSearchResult(Film film)
    {
        var result = new RemoteSearchResult
        {
            Name = film.SearchLabel ?? film.Title,
            ProductionYear = film.Year,
            PremiereDate = film.ReleaseDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            Overview = film.Overview,
            ImageUrl = film.PrimaryImageUrl,
            SearchProviderName = Name
        };
        result.SetProviderId(Name, film.Id);
        return result;
    }
}

public abstract class MovieExternalId(string key, Func<bool> isEnabled) : IExternalId, IExternalUrlProvider
{
    public string Name => key;
    public string Key => key;
    public string ProviderName => key;
    public ExternalIdMediaType? Type => null;
    public bool Supports(IHasProviderIds item) => item is Movie { ExtraType: null } && isEnabled();
    protected abstract string? FilmUrl(string input);

    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        if (Supports(item) && item.GetProviderId(Key) is { Length: > 0 } id && FilmUrl(id) is { } url)
            yield return url;
    }
}
