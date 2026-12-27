using System.Net;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.MovieMetadata;

public abstract class MovieProvider(string name, FilmCatalog catalog, ILibraryManager library, Func<bool> isEnabled)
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
            return matches.Select(ToSearchResult).ToArray();
        }

        if (!CanSearchByTitle(searchInfo))
            return [];

        var results = await catalog.SearchAsync(searchInfo.Name.Trim(), searchInfo.Year, cancellationToken);
        return results.Films.Select(ToSearchResult).ToArray();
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

            var parsed = library.ParseName(info.Name);
            var title = string.IsNullOrWhiteSpace(parsed.Name) ? info.Name : parsed.Name;
            var year = info.Year ?? parsed.Year;
            var candidates = await catalog.SearchAsync(title, year, cancellationToken);
            var match = candidates.UniqueMatch(title, year);
            if (match is null || !isEnabled())
                return new();

            film = await catalog.LookupAsync(match.Id, cancellationToken);
            if (film is null || film.Id != match.Id || !FilmTitle.Matches(film, title, year))
                return new();
        }

        if (film is null)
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
        !string.IsNullOrWhiteSpace(info.Name) && info.ProviderIds?.Values.Any(value => !string.IsNullOrWhiteSpace(value)) != true;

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
