using System.Globalization;
using System.Text.Json;
using HtmlAgilityPack;
using Jellyfin.MovieMetadata;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed class GeviCatalog(CatalogHttp http, ILogger logger) : FilmCatalog(http)
{
    internal const string Origin = "https://gayeroticvideoindex.com/";
    private static readonly string[] Columns = ["", "title", "release", "company", "line", "type", "rating", "category"];

    internal static string? ParseId(string input)
    {
        var value = input.Trim();
        if (Uri.TryCreate(value, UriKind.Absolute, out var url))
        {
            if (!HtmlFields.IsSiteUrl(url, "gayeroticvideoindex.com"))
                return null;
            var parts = url.AbsolutePath.TrimEnd('/').Split('/');
            if (parts.Length != 3 || parts[1] != "video")
                return null;
            value = parts[2];
        }
        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id.ToString(CultureInfo.InvariantCulture) : null;
    }

    public override async Task<Film?> LookupAsync(string input, CancellationToken token)
    {
        var id = ParseId(input);
        if (id is null)
            return null;
        var page = await Http.GetAsync("video/" + id, token);
        if (page is null || ParseId(page.Address.AbsoluteUri) != id)
            return null;
        var film = ParseFilm(page.Text, id);
        if (film is null)
            logger.LogWarning("GEVI returned a page without a recognizable film record");
        return film;
    }

    public override async Task<FilmSearch> SearchAsync(string title, int? year, CancellationToken token)
    {
        if (title.Trim().Length < 3)
            return FilmSearch.Empty;
        var page = await Http.GetAsync(SearchPath(title), token);
        if (page is null)
            return FilmSearch.Empty;
        try
        {
            return ParseSearch(page.Text, year);
        }
        catch (JsonException)
        {
            logger.LogWarning("GEVI title search returned an unrecognized response");
            return FilmSearch.Empty;
        }
    }

    // These are the movie table columns sent by GEVI's own title-search form.
    private static string SearchPath(string title)
    {
        var query = new Dictionary<string, string?>
        {
            ["draw"] = "1", ["start"] = "0", ["length"] = "50",
            ["search[value]"] = title, ["search[regex]"] = "false",
            ["order[0][column]"] = "1", ["order[0][dir]"] = "asc"
        };
        for (var i = 0; i < Columns.Length; i++)
        {
            var prefix = $"columns[{i}]";
            query[prefix + "[data]"] = i == 0 ? "" : i.ToString(CultureInfo.InvariantCulture);
            query[prefix + "[name]"] = Columns[i];
            query[prefix + "[searchable]"] = "true";
            query[prefix + "[orderable]"] = i == 0 ? "false" : "true";
            query[prefix + "[search][value]"] = i == 1 ? "containing" : "";
            query[prefix + "[search][regex]"] = "false";
        }
        return QueryHelpers.AddQueryString("shtt", query);
    }

    internal static FilmSearch ParseSearch(string json, int? year)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new JsonException("Missing movie rows");
        var complete = root.TryGetProperty("recordsFiltered", out var filtered)
            && int.TryParse(filtered.ToString(), out var count) && count == rows.GetArrayLength();
        var films = new Dictionary<string, Film>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 3 || row[1].ValueKind != JsonValueKind.String)
            {
                complete = false;
                continue;
            }
            var link = HtmlFields.Parse(row[1].GetString()!).SelectSingleNode("//a[@href]");
            var title = HtmlFields.Text(link);
            var href = link?.GetAttributeValue("href", "");
            if (title is null || string.IsNullOrEmpty(href) || !Uri.TryCreate(new Uri(Origin), href, out var uri) || ParseId(uri.AbsoluteUri) is not { } id)
            {
                complete = false;
                continue;
            }
            var filmYear = ReadYear(row[2].ToString());
            if (year is null || year == filmYear)
                films.TryAdd(id, new Film(id, title, filmYear));
        }
        return new FilmSearch(films.Values.ToArray(), complete);
    }

    internal static Film? ParseFilm(string html, string id)
    {
        var data = HtmlFields.Parse(html).SelectSingleNode("//section[@id='data']");
        var header = data?.SelectSingleNode(".//section[.//h1]");
        var title = HtmlFields.Text(header?.SelectSingleNode(".//h1"));
        var table = header?.SelectSingleNode(".//table[.//th[normalize-space()='Released']]");
        if (title is null || table is null)
            return null;
        var headings = table.Descendants("th").Select(HtmlFields.Text).ToList();
        var cells = table.Descendants("td").ToList();
        var yearColumn = headings.IndexOf("Released");
        var year = yearColumn >= 0 && yearColumn < cells.Count ? ReadYear(HtmlFields.Text(cells[yearColumn])) : null;
        var studio = header!.SelectSingleNode(".//div[normalize-space(text())='Studio:']/following-sibling::*[1]");
        var studios = studio is null ? [] : HtmlFields.Names(studio.Descendants("a"));
        if (studios.Length == 0 && HtmlFields.Text(studio) is { } studioName)
            studios = [studioName];
        var cast = data!.SelectSingleNode(".//div[normalize-space(text())='Cast Credits']/following-sibling::*[1]");
        var overview = data.SelectSingleNode(".//span[normalize-space(text())='Description source:']/parent::*/following-sibling::div[1]");
        return new Film(id, title, year)
        {
            Studios = studios,
            Overview = HtmlFields.Text(overview),
            Cast = Credits(cast, "performer"),
            Directors = Credits(header, "director")
        };
    }

    private static string[] Credits(HtmlNode? section, string type)
    {
        if (section is null) return [];
        return HtmlFields.Names(section.Descendants("a").Where(a =>
        {
            var href = a.GetAttributeValue("href", "");
            return Uri.TryCreate(new Uri(Origin), href, out var uri)
                && HtmlFields.IsSiteUrl(uri, "gayeroticvideoindex.com")
                && uri.AbsolutePath.StartsWith("/" + type + "/", StringComparison.Ordinal);
        }));
    }

    private static int? ReadYear(string? raw) => int.TryParse(raw, out var year) && year is >= 1000 and <= 9999 ? year : null;
}
