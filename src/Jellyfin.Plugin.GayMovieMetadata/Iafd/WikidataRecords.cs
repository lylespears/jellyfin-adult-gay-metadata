using System.Globalization;
using System.Text.Json;

namespace Jellyfin.Plugin.GayMovieMetadata;

// No part of this query is derived from a library item. The count and the records come from
// the same materialized result, so a truncated response cannot replace the current catalog.
internal static class WikidataRecords
{
    internal const string Query = """
        SELECT ?film ?field ?value ?expected
        WITH { SELECT DISTINCT ?film WHERE { ?film wdt:P12654 [] } } AS %films
        WITH {
          SELECT DISTINCT ?film ?field ?value WHERE {
            {
              INCLUDE %films .
              VALUES (?property ?field) {
                (wdt:P12654 "id") (wdt:P5098 "legacy") (wdt:P345 "imdb")
                (wdt:P4947 "tmdb") (wdt:P1476 "original")
              }
              ?film ?property ?value .
            } UNION {
              INCLUDE %films .
              VALUES (?property ?field) { (rdfs:label "title") (skos:altLabel "alias") }
              ?film ?property ?value .
              FILTER(LANG(?value) = "en")
            } UNION {
              INCLUDE %films .
              ?film p:P577 ?statement .
              ?statement a wikibase:BestRank ; psv:P577 ?time .
              ?time wikibase:timeValue ?date ; wikibase:timePrecision ?precision .
              BIND(IF(?precision >= 9, YEAR(?date), 0) AS ?value)
              BIND("year" AS ?field)
            } UNION {
              INCLUDE %films .
              VALUES (?property ?field) {
                (wdt:P161 "cast") (wdt:P57 "director") (wdt:P272 "studio")
              }
              ?film ?property ?person .
              ?person rdfs:label ?value .
              FILTER(LANG(?value) = "en")
            }
          }
        } AS %rows
        WHERE {
          { INCLUDE %rows }
          UNION { SELECT (COUNT(*) AS ?expected) WHERE { INCLUDE %rows } }
        }
        """;

    internal static LocalCatalog.Row[] Parse(JsonElement root, CancellationToken token)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("head", out var head)
            || head.ValueKind != JsonValueKind.Object || !head.TryGetProperty("vars", out var vars)
            || vars.ValueKind != JsonValueKind.Array || !vars.EnumerateArray().Select(Text).ToHashSet()
                .SetEquals(["film", "field", "value", "expected"])
            || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Object
            || !results.TryGetProperty("bindings", out var bindings) || bindings.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Unrecognized Wikidata query response.");

        var films = new Dictionary<string, Entry>(StringComparer.Ordinal);
        int? expected = null;
        foreach (var row in bindings.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (row.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Invalid Wikidata binding.");
            if (row.TryGetProperty("expected", out _))
            {
                if (expected.HasValue || row.TryGetProperty("film", out _) || row.TryGetProperty("field", out _)
                    || row.TryGetProperty("value", out _) || !int.TryParse(Value(row, "expected", "literal"),
                        NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count <= 0)
                    throw new InvalidDataException("Invalid Wikidata result count.");
                expected = count;
                continue;
            }

            var film = Value(row, "film", "uri");
            const string prefix = "http://www.wikidata.org/entity/Q";
            if (!film.StartsWith(prefix, StringComparison.Ordinal) || film.Length == prefix.Length
                || !film.AsSpan(prefix.Length).ContainsOnlyDigits())
                throw new InvalidDataException("Invalid Wikidata film identifier.");
            if (!films.TryGetValue(film, out var entry))
                films.Add(film, entry = new Entry());
            var field = Value(row, "field", "literal");
            var value = Value(row, "value", "literal");
            var language = row.GetProperty("value").TryGetProperty("xml:lang", out var lang) ? Text(lang) : null;
            entry.Add(field, value, language);
        }
        if (expected != bindings.GetArrayLength() - 1 || films.Count == 0)
            throw new InvalidDataException("Incomplete Wikidata result set.");
        if (films.Values.Any(entry => !entry.Values("id").Any()))
            throw new InvalidDataException("A Wikidata film is missing its IAFD identifier.");

        var sharedIds = Shared(films.Values, "id");
        var sharedLegacy = Shared(films.Values, "legacy");
        var sharedImdb = Shared(films.Values, "imdb");
        var sharedTmdb = Shared(films.Values, "tmdb");
        var records = new List<LocalCatalog.Row>(films.Count);
        foreach (var entry in films.Values)
        {
            token.ThrowIfCancellationRequested();
            var id = entry.Single("id");
            var title = entry.Single("title") ?? entry.OriginalTitle;
            if (id is null || sharedIds.Contains(id) || title is null) continue;
            var aliases = entry.Values("alias").Concat(entry.Values("original"))
                .Where(a => !a.Equals(title, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
            records.Add(new(id, title, int.TryParse(entry.Single("year"), out var year) ? year : null, null, null,
                entry.Values("studio").ToArray(), entry.Values("cast").ToArray(), entry.Values("director").ToArray(),
                entry.Values("legacy").Where(url => !sharedLegacy.Contains(url)).ToArray())
            {
                Aliases = aliases,
                ImdbIds = entry.Single("imdb") is { } imdb && !sharedImdb.Contains(imdb) ? [imdb] : [],
                TmdbIds = entry.Single("tmdb") is { } tmdb && !sharedTmdb.Contains(tmdb) ? [tmdb] : []
            });
        }
        if (records.Count == 0) throw new InvalidDataException("Wikidata returned no usable films.");
        return records.ToArray();
    }

    private static HashSet<string> Shared(IEnumerable<Entry> films, string field) =>
        films.SelectMany(f => f.Values(field).Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string Value(JsonElement row, string name, string type)
    {
        if (!row.TryGetProperty(name, out var binding) || binding.ValueKind != JsonValueKind.Object
            || !binding.TryGetProperty("type", out var t) || Text(t) != type
            || !binding.TryGetProperty("value", out var v) || Text(v) is not { } value)
            throw new InvalidDataException("Invalid Wikidata " + name + " binding.");
        return value;
    }

    private static string? Text(JsonElement element) =>
        element.ValueKind == JsonValueKind.String ? element.GetString() : null;

    private static bool ContainsOnlyDigits(this ReadOnlySpan<char> text) =>
        text.Length > 0 && text.IndexOfAnyExceptInRange('0', '9') == -1;

    private sealed class Entry
    {
        private readonly Dictionary<string, HashSet<string>> _fields = new(StringComparer.Ordinal);
        private readonly HashSet<string> _englishOriginals = new(StringComparer.Ordinal);

        internal string? OriginalTitle =>
            _englishOriginals.Count == 1 ? _englishOriginals.First() : Single("original");

        internal void Add(string field, string value, string? language)
        {
            var trimmed = value.Trim();
            var normalized = field switch
            {
                "id" => IafdReference.CanonicalUuid(trimmed) ?? throw new InvalidDataException("Malformed IAFD film UUID."),
                "legacy" => IafdReference.Parse(IafdReference.Origin + "title.rme/title=" + trimmed) is { Uuid: null } legacy
                    ? IafdReference.Origin + legacy.Path : null,
                "imdb" => trimmed.StartsWith("tt", StringComparison.Ordinal) && trimmed.AsSpan(2).ContainsOnlyDigits() ? trimmed : null,
                "tmdb" => int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
                    ? n.ToString(CultureInfo.InvariantCulture) : null,
                "year" => int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y is >= 1000 and <= 9999
                    ? y.ToString(CultureInfo.InvariantCulture) : "unknown",
                "title" or "alias" or "original" or "studio" or "director" or "cast" => trimmed.Length > 0 ? trimmed : null,
                _ => throw new InvalidDataException("Unrecognized Wikidata film field.")
            };
            if (normalized is null) return;
            if (field == "original" && language is not null && (language.Equals("en", StringComparison.OrdinalIgnoreCase)
                || language.StartsWith("en-", StringComparison.OrdinalIgnoreCase)))
                _englishOriginals.Add(normalized);
            if (!_fields.TryGetValue(field, out var values))
                _fields.Add(field, values = new(StringComparer.Ordinal));
            values.Add(normalized);
        }

        internal IEnumerable<string> Values(string field) =>
            _fields.TryGetValue(field, out var values) ? values.Order(StringComparer.Ordinal) : [];

        internal string? Single(string field) =>
            _fields.TryGetValue(field, out var values) && values.Count == 1 ? values.First() : null;
    }
}
