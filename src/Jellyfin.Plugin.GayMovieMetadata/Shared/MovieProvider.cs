using System.Net;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.MovieMetadata;

public abstract class MovieProvider(string name, FilmCatalog catalog, Func<bool> isEnabled)
    : IRemoteMetadataProvider<Movie, MovieInfo>, IDisposable
{
    public string Name => name;

    public async Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
    {
        if (!isEnabled())
            return [];

        var id = searchInfo.GetProviderId(Name);
        if (!string.IsNullOrWhiteSpace(id))
        {
            var matches = await catalog.IdentifyByIdAsync(id.Trim(), cancellationToken);
            return isEnabled() ? matches.Select(ToSearchResult).ToArray() : [];
        }

        if (!CanSearchByTitle(searchInfo))
            return [];

        var matchesByText = await SmartMatcher.FindAsync(catalog, searchInfo, cancellationToken);
        if (!isEnabled()) return [];
        var duplicates = matchesByText.Ranked.GroupBy(f => (FilmTitle.Normalize(f.Title), f.Year))
            .Where(group => group.Count() > 1).SelectMany(group => group).Select(f => f.Id).ToHashSet();
        return matchesByText.Ranked.Select(f =>
        {
            var result = ToSearchResult(f);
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
        if (!isEnabled())
            return new();

        var id = info.GetProviderId(Name);
        Film? film;
        if (!string.IsNullOrWhiteSpace(id))
        {
            film = await catalog.LookupAsync(id.Trim(), cancellationToken);
        }
        else
        {
            if (!CanSearchByTitle(info))
                return new();

            var matches = await SmartMatcher.FindAsync(catalog, info, cancellationToken);
            film = matches.Automatic;
        }

        if (film is null || !isEnabled())
            return new();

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
            result.AddPerson(new PersonInfo { Name = actor, Type = PersonKind.Actor });
        foreach (var director in film.Directors)
            result.AddPerson(new PersonInfo { Name = director, Type = PersonKind.Director });
        return result;
    }

    // These providers publish text results and never advertise remote images.
    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    public void Dispose() => catalog.Dispose();

    private static bool CanSearchByTitle(MovieInfo info) =>
        (!string.IsNullOrWhiteSpace(info.Name) || !string.IsNullOrWhiteSpace(info.Path)) && info.ProviderIds?.Values.Any(value => !string.IsNullOrWhiteSpace(value)) != true;

    private RemoteSearchResult ToSearchResult(Film film)
    {
        var result = new RemoteSearchResult
        {
            Name = film.Title,
            ProductionYear = film.Year,
            PremiereDate = film.ReleaseDate?.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            Overview = film.Overview,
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
