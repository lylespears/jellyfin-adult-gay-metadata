using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.MovieMetadata;

public sealed record Film(string Id, string Title, int? Year)
{
    public DateOnly? ReleaseDate { get; init; }
    public string? Overview { get; init; }
    public IReadOnlyList<string> Studios { get; init; } = [];
    public IReadOnlyList<string> Cast { get; init; } = [];
    public IReadOnlyList<string> Directors { get; init; } = [];
}

public sealed record FilmSearch(IReadOnlyList<Film> Films, bool IsComplete)
{
    public static readonly FilmSearch Empty = new([], true);

    public Film? UniqueMatch(string title, int? year)
    {
        if (!IsComplete)
            return null;

        var candidates = Films.Where(f => FilmTitle.Matches(f, title, year)).Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }
}

public static partial class FilmTitle
{
    [GeneratedRegex(@"[^\p{L}\p{M}\p{Nd}]+")]
    private static partial Regex Separators();

    public static string Normalize(string title) =>
        Separators().Replace(title.Normalize(NormalizationForm.FormKC), " ").Trim().ToUpperInvariant();

    public static bool Matches(Film film, string title, int? year)
    {
        var normalized = Normalize(title);
        return normalized.Length > 0 && normalized == Normalize(film.Title) && (year is null || film.Year == year);
    }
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
    public void Dispose() => Http.Dispose();
}
