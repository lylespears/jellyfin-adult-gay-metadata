using System.Globalization;
using System.Text.Json;
using Jellyfin.MovieMetadata;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed class LocalCatalog(ILogger logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Snapshot _current = new();
    private string? _path;
    private (DateTime Modified, long Length)? _stamp;

    internal sealed class Snapshot
    {
        private readonly Dictionary<string, Film> _byId = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Film> _byLegacy = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Title, Film Film)> _titles = [];
        private readonly Dictionary<string, Film?> _tmdb = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Film?> _imdb = new(StringComparer.Ordinal);

        internal Film? MatchExternalIds(IHasProviderIds ids)
        {
            if (IafdCatalog.IsGeviScene(ids)) return null;
            var tmdb = ids.GetProviderId("Tmdb")?.Trim();
            var imdb = ids.GetProviderId("Imdb")?.Trim();
            var byTmdb = int.TryParse(tmdb, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                ? _tmdb.GetValueOrDefault(number.ToString(CultureInfo.InvariantCulture)) : null;
            var digits = imdb?.StartsWith("tt", StringComparison.OrdinalIgnoreCase) == true ? imdb[2..] : imdb;
            var byImdb = !string.IsNullOrEmpty(digits) && digits.All(char.IsAsciiDigit) ? _imdb.GetValueOrDefault("tt" + digits) : null;
            if (string.IsNullOrEmpty(tmdb)) return byImdb;
            if (string.IsNullOrEmpty(imdb)) return byTmdb;
            return byTmdb is not null && byImdb?.Id == byTmdb.Id ? byTmdb : null;
        }

        internal Film? Find(IafdReference reference) => reference.Uuid is { } id
            ? _byId.GetValueOrDefault(id) : _byLegacy.GetValueOrDefault(reference.Path);

        internal FilmSearch Search(string title, int? year)
        {
            var query = FilmTitle.Normalize(title);
            if (query.Length == 0)
                return FilmSearch.Empty;
            var hits = _titles.Where(entry => entry.Title.Contains(query, StringComparison.Ordinal) && (year is null || entry.Film.Year == year))
                .OrderByDescending(entry => entry.Title == query)
                .Select(entry => entry.Film).DistinctBy(f => f.Id).Take(51).ToArray();
            return new FilmSearch(hits.Take(50).ToArray(), hits.Length <= 50);
        }

        internal FilmSearch Find(MovieSearch query)
        {
            var result = FilmSearch.Empty;
            foreach (var title in query.Titles)
                result = result.Merge(Search(title, query.Year));
            var input = " " + FilmTitle.Normalize(query.Text) + " ";
            var people = query.Cast.Select(FilmTitle.Normalize).ToHashSet();
            var studio = FilmTitle.Normalize(query.Studio ?? "");
            var suggestions = _titles.Where(entry => query.Year is null || entry.Film.Year == query.Year)
                .Where(entry => (entry.Title.Length >= 4 && input.Contains(" " + entry.Title + " ", StringComparison.Ordinal))
                    || (query.Parts.Count >= 2 && entry.Film.Cast.Any(a => people.Contains(FilmTitle.Normalize(a)))
                        && (people.Count >= 2 || entry.Film.Studios.Any(s => FilmTitle.Normalize(s) == studio))))
                .Select(entry => entry.Film).DistinctBy(f => f.Id).Take(51).ToArray();
            return result.Merge(new FilmSearch(suggestions.Take(50).ToArray(), suggestions.Length <= 50));
        }

        internal void Add(Row row)
        {
            var id = IafdReference.CanonicalUuid(row.Id ?? "");
            if (id is null || string.IsNullOrWhiteSpace(row.Title))
                throw new InvalidDataException("Each film needs a UUID and a title.");
            if (row.Year is < 1000 or > 9999 || (row.Year.HasValue && row.ReleaseDate.HasValue && row.Year != row.ReleaseDate.Value.Year))
                throw new InvalidDataException("A film has an invalid year or conflicting release date.");
            var film = new Film(id, row.Title.Trim(), row.Year ?? row.ReleaseDate?.Year)
            {
                ReleaseDate = row.ReleaseDate, Overview = row.Overview?.Trim(),
                Studios = Clean(row.Studios), Cast = Clean(row.Cast), Directors = Clean(row.Directors), Aliases = Clean(row.Aliases)
            };
            if (!_byId.TryAdd(id, film))
                throw new InvalidDataException("Duplicate film UUID.");
            foreach (var title in film.Aliases.Prepend(film.Title).Select(FilmTitle.Normalize).Where(t => t.Length > 0).Distinct())
                _titles.Add((title, film));
            AddExternalIds(_tmdb, row.TmdbIds, film);
            AddExternalIds(_imdb, row.ImdbIds, film);
            foreach (var alias in Clean(row.LegacyUrls))
            {
                if (IafdReference.Parse(alias) is not { Uuid: null } legacy)
                    throw new InvalidDataException("Invalid legacy film URL.");
                if (_byLegacy.TryGetValue(legacy.Path, out var existing) && existing.Id != id)
                    throw new InvalidDataException("A legacy film URL maps to multiple UUIDs.");
                _byLegacy[legacy.Path] = film;
            }
        }

        private static void AddExternalIds(Dictionary<string, Film?> index, string?[]? ids, Film film)
        {
            foreach (var id in Clean(ids))
                if (!index.TryAdd(id, film) && index[id]?.Id != film.Id)
                    index[id] = null; // Shared external IDs cannot identify a unique film.
        }

        private static string[] Clean(string?[]? values) => (values ?? [])
            .Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal sealed record Row(string? Id, string? Title, int? Year, DateOnly? ReleaseDate, string? Overview,
        string?[]? Studios, string?[]? Cast, string?[]? Directors, string?[]? LegacyUrls)
    {
        public string?[]? TmdbIds { get; init; }
        public string?[]? ImdbIds { get; init; }
        public string?[]? Aliases { get; init; }
    }

    internal async Task<Snapshot> ReadAsync(string path, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (path != _path)
            {
                _path = path;
                _stamp = null;
                _current = new();
            }
            if (!Path.IsPathFullyQualified(path))
            {
                logger.LogWarning("IAFD catalog path must be absolute");
                return _current;
            }
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                if (_stamp is not null)
                {
                    _current = new();
                    _stamp = null;
                }
                return _current;
            }
            var stamp = (file.LastWriteTimeUtc, file.Length);
            if (stamp == _stamp)
                return _current;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var next = new Snapshot();
            try
            {
                await foreach (var row in JsonSerializer.DeserializeAsyncEnumerable<Row>(stream, Json, token))
                    next.Add(row ?? throw new InvalidDataException("Empty film row."));
                _current = next;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                logger.LogWarning("Invalid IAFD catalog ({Reason}). Keeping the last readable catalog at this path", ex.Message);
            }
            _stamp = stamp;
            return _current;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogWarning("Could not read the IAFD catalog ({Reason})", ex.GetType().Name);
            return _current;
        }
        finally
        {
            _gate.Release();
        }
    }
}
