using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.MovieMetadata;

public sealed record ActorReference(string Id, string? ImageUrl);

public sealed record Film(string Id, string Title, int? Year)
{
    internal string? SearchLabel { get; init; }
    public DateOnly? ReleaseDate { get; init; }
    public string? Overview { get; init; }
    public string? PrimaryImageUrl { get; init; }
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public IReadOnlyList<string> Studios { get; init; } = [];
    public IReadOnlyList<string> Cast { get; init; } = [];
    public IReadOnlyDictionary<string, ActorReference> ActorReferences { get; init; } =
        ReadOnlyDictionary<string, ActorReference>.Empty;
    public IReadOnlyList<string> Directors { get; init; } = [];
}

public sealed record FilmSearch(IReadOnlyList<Film> Films, bool IsComplete)
{
    public static readonly FilmSearch Empty = new([], true);

    internal static readonly FilmSearch Unavailable = new([], false);

    internal FilmSearch Merge(FilmSearch other) =>
        new(Films.Concat(other.Films).DistinctBy(f => f.Id).ToArray(), IsComplete && other.IsComplete);
}

public static partial class FilmTitle
{
    [GeneratedRegex(@"[^\p{L}\p{M}\p{Nd}]+")]
    private static partial Regex Separators();

    public static string Normalize(string title) =>
        Separators().Replace(title.Normalize(NormalizationForm.FormKC), " ").Trim().ToUpperInvariant();
}

public abstract class FilmCatalog(CatalogHttp http) : IDisposable
{
    protected CatalogHttp Http { get; } = http;
    public abstract Task<Film?> LookupAsync(string input, CancellationToken token);
    public virtual async Task<IReadOnlyList<Film>> IdentifyByIdAsync(string input, CancellationToken token)
    {
        var film = await LookupAsync(input, token);
        return film is null ? [] : [film];
    }

    public abstract Task<FilmSearch> SearchAsync(string title, int? year, CancellationToken token);
    internal virtual bool SupportsLookup(MediaBrowser.Model.Entities.IHasProviderIds ids) => true;
    internal virtual Task<Film?> MatchExternalIdsAsync(MediaBrowser.Model.Entities.IHasProviderIds ids, CancellationToken token) =>
        Task.FromResult<Film?>(null);
    internal virtual async Task<FilmSearch> FindAsync(MovieSearch query, CancellationToken token)
    {
        var result = FilmSearch.Empty;
        foreach (var title in query.Titles)
            result = result.Merge(await SearchAsync(title, query.Year, token));
        return result;
    }

    public void Dispose() => Http.Dispose();
}
