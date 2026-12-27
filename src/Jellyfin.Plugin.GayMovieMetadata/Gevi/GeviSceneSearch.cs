using System.Globalization;
using System.Text.Json;
using Jellyfin.MovieMetadata;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed partial class GeviCatalog
{
    private static readonly string[] CompanyColumns = ["name", "lines"];
    private static readonly string[] PerformerColumns =
        ["", "", "skin", "build", "eyes", "hair", "bodyhair", "facialhair", "tattoo", "piercing", "foreskin", "picture", "notes", "aka"];
    private sealed record Credit(string Kind, string Id, string Name);

    internal override async Task<FilmSearch> FindAsync(MovieSearch query, CancellationToken token)
    {
        var movies = FilmSearch.Empty;
        // For a studio - title - cast filename the outer credits have their own GEVI indexes.
        var titles = query.Parts.Count > 2 ? query.Titles.Take(2) : query.Titles;
        foreach (var title in titles)
            movies = movies.Merge(await SearchAsync(title, query.Year, token));
        if (query.Parts.Count < 2 && query.Cast.Count < 2)
            return movies;

        var complete = movies.IsComplete;
        var films = movies.Films.ToDictionary(f => f.Id);
        // Movie search rows omit the cast. Read only title candidates that could qualify for automatic matching.
        var normalized = query.Titles.Select(FilmTitle.Normalize).ToHashSet();
        var exact = movies.Films.Where(f => normalized.Contains(FilmTitle.Normalize(f.Title))).Take(6).ToArray();
        if (exact.Length > 5) complete = false;
        foreach (var hit in exact.Take(5))
        {
            if (await LookupAsync(hit.Id, token) is { } details) films[hit.Id] = details;
            else complete = false;
        }
        var result = new FilmSearch(films.Values.ToArray(), complete);
        var scenes = FilmSearch.Empty;

        if (query.Studio is { } studio)
        {
            var (companies, all) = await FindCreditAsync("company", studio, token);
            complete &= all;
            foreach (var company in companies)
            {
                var title = query.Parts.Count == 2 ? query.Parts[1] : query.Titles[0];
                scenes = scenes.Merge(await EpisodesAsync(company, title, token));
                if (scenes.Films.Count == 0 && query.Cast.Count >= 2)
                    scenes = scenes.Merge(await EpisodesAsync(company, query.Cast[0], token));
            }
        }

        if (!scenes.Films.Any(f => normalized.Contains(FilmTitle.Normalize(f.Title))))
        {
            // One resolved performer's filmography already contains every scene credited to them.
            foreach (var actor in query.Cast.Take(2))
            {
                var (people, all) = await FindCreditAsync("performer", actor, token);
                complete &= all;
                foreach (var person in people)
                {
                    var title = query.Parts.Count == 2 ? query.Parts[0] : query.Titles[0];
                    scenes = scenes.Merge(await EpisodesAsync(person, title, token));
                    if (scenes.Films.Count == 0 && query.Cast.FirstOrDefault(a => a != actor) is { } costar)
                        scenes = scenes.Merge(await EpisodesAsync(person, costar, token));
                }
                if (scenes.Films.Count > 0) break;
            }
        }
        return result.Merge(scenes with { IsComplete = scenes.IsComplete && complete });
    }

    private async Task<(IReadOnlyList<Credit>, bool)> FindCreditAsync(string kind, string name, CancellationToken token)
    {
        if (name.Length < 3) return ([], true);
        var company = kind == "company";
        var path = TablePath(company ? "shco" : "shpr", name, company ? CompanyColumns : PerformerColumns);
        var page = await Http.GetAsync(path, token);
        if (page is null) return ([], false);
        try
        {
            using var doc = JsonDocument.Parse(page.Text);
            var (rows, complete) = ReadRows(doc.RootElement);
            var matches = new Dictionary<string, Credit>();
            foreach (var row in rows.EnumerateArray())
            {
                var cell = Cell(row, company ? 0 : 1);
                if (cell is null) { complete = false; continue; }
                var links = HtmlFields.Parse(cell).Descendants("a").ToArray();
                if (links.Length == 0) complete = false;
                foreach (var link in links)
                {
                    var label = HtmlFields.Text(link);
                    if (label is null || FilmTitle.Normalize(label) != FilmTitle.Normalize(name)) continue;
                    if (Reference(link.GetAttributeValue("href", ""), kind) is { } id)
                        matches.TryAdd(id, new(kind, id, label));
                    else complete = false;
                }
            }
            return (matches.Values.Take(2).ToArray(), complete && matches.Count <= 2);
        }
        catch (JsonException)
        {
            logger.LogWarning("GEVI credit search returned an unrecognized response");
            return ([], false);
        }
    }

    private async Task<FilmSearch> EpisodesAsync(Credit credit, string term, CancellationToken token)
    {
        var company = credit.Kind == "company";
        var path = TablePath(company ? "coep" : "prep", term, new string[company ? 4 : 7]);
        path = QueryHelpers.AddQueryString(path, company ? "CompanyID" : "NameKey", credit.Id);
        if (!company) path = QueryHelpers.AddQueryString(path, "PerformerName", credit.Name);
        var page = await Http.GetAsync(path, token);
        if (page is null) return FilmSearch.Unavailable;
        try
        {
            return ParseEpisodes(page.Text, company, credit.Name);
        }
        catch (JsonException)
        {
            logger.LogWarning("GEVI scene search returned an unrecognized response");
            return FilmSearch.Unavailable;
        }
    }

    internal static FilmSearch ParseEpisodes(string json, bool company, string credit)
    {
        using var doc = JsonDocument.Parse(json);
        var (rows, complete) = ReadRows(doc.RootElement);
        var films = new List<Film>();
        foreach (var row in rows.EnumerateArray())
        {
            var link = HtmlFields.Parse(Cell(row, 2) ?? "").SelectSingleNode("//a[@href]");
            var title = HtmlFields.Text(link);
            var id = Reference(link?.GetAttributeValue("href", "") ?? "", "episode");
            if (title is null || id is null) { complete = false; continue; }
            var rawDate = Cell(row, 1);
            DateOnly? date = DateOnly.TryParseExact(rawDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var value) ? value : null;
            var cast = Credits(HtmlFields.Parse(Cell(row, company ? 3 : 6) ?? ""), "performer");
            films.Add(new("episode/" + id, title, date?.Year ?? ReadYear(rawDate))
            {
                ReleaseDate = date,
                Studios = company ? [credit] : Credits(HtmlFields.Parse(Cell(row, 4) ?? ""), "company"),
                Cast = company ? cast : cast.Append(credit).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            });
        }
        return new(films, complete);
    }

    private static string? Reference(string href, string kind)
    {
        if (!Uri.TryCreate(new Uri(Origin), href, out var uri) || !HtmlFields.IsSiteUrl(uri, "gayeroticvideoindex.com"))
            return null;
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        return parts.Length == 2 && parts[0] == kind ? GeviReference.CanonicalNumber(parts[1]) : null;
    }

    private static string? Cell(JsonElement row, int column) =>
        row.ValueKind == JsonValueKind.Array && row.GetArrayLength() > column && row[column].ValueKind == JsonValueKind.String
            ? row[column].GetString() : null;

    private static (JsonElement Rows, bool Complete) ReadRows(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new JsonException("Missing GEVI search rows");
        return (rows, root.TryGetProperty("recordsFiltered", out var total)
            && int.TryParse(total.ToString(), out var count) && count == rows.GetArrayLength());
    }

    // Parameters emitted by GEVI's public movie, company and performer DataTables.
    private static string TablePath(string table, string term, string[] columns)
    {
        var episode = table is "coep" or "prep";
        var query = new Dictionary<string, string?>
        {
            ["draw"] = "1", ["start"] = "0", ["length"] = "50",
            ["search[value]"] = term, ["search[regex]"] = "false",
            ["order[0][column]"] = table == "shco" ? "0" : "1", ["order[0][dir]"] = episode ? "desc" : "asc"
        };
        for (var i = 0; i < columns.Length; i++)
        {
            var prefix = $"columns[{i}]";
            var control = i == 0 && table != "shco";
            query[prefix + "[data]"] = control ? "" : i.ToString(CultureInfo.InvariantCulture);
            query[prefix + "[name]"] = columns[i] ?? "";
            query[prefix + "[searchable]"] = "true";
            query[prefix + "[orderable]"] = control || (table == "coep" && i == 3) || (table == "prep" && i >= 5) ? "false" : "true";
            query[prefix + "[search][value]"] = !episode && i == 1 ? "containing" : "";
            query[prefix + "[search][regex]"] = "false";
        }
        return QueryHelpers.AddQueryString(table, query);
    }
}
