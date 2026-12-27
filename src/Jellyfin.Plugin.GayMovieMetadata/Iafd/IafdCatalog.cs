using System.Globalization;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Jellyfin.MovieMetadata;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed partial class IafdCatalog(CatalogHttp http, ILogger logger, string defaultCatalog, Func<PluginConfiguration> settings, WikidataIndex? index = null)
    : FilmCatalog(http)
{
    private readonly LocalCatalog _local = new(logger);

    public override async Task<Film?> LookupAsync(string input, CancellationToken token)
    {
        var reference = IafdReference.Parse(input);
        if (reference is null)
            return null;
        var config = settings();
        var snapshot = await _local.ReadAsync(CatalogPath(config), token);
        var localFilm = snapshot.Find(reference) ?? (await ManagedAsync(config, token))?.Find(reference);
        if (localFilm is not null || !config.EnableWebsiteLookup)
            return localFilm;

        var page = await Http.GetAsync(reference.Path, token);
        if (page is null)
            return null;
        var film = ParseFilm(page, reference);
        if (film is null)
            logger.LogWarning("IAFD returned a page without a verifiable film record");
        return film;
    }

    public override Task<FilmSearch> SearchAsync(string title, int? year, CancellationToken token) =>
        SearchBothAsync(s => s.Search(title, year), token);

    internal override Task<FilmSearch> FindAsync(MovieSearch query, CancellationToken token) =>
        SearchBothAsync(s => s.Find(query), token);

    private async Task<FilmSearch> SearchBothAsync(Func<LocalCatalog.Snapshot, FilmSearch> search, CancellationToken token)
    {
        var config = settings();
        var local = search(await _local.ReadAsync(CatalogPath(config), token));
        var managed = await ManagedAsync(config, token);
        return managed is null ? local : local.Merge(search(managed));
    }

    internal static bool IsGeviScene(IHasProviderIds ids) =>
        ids.GetProviderId("GEVI") is { Length: > 0 } gevi && GeviReference.Parse(gevi) is { IsScene: true };

    internal override bool SupportsLookup(IHasProviderIds ids) => !IsGeviScene(ids);

    internal override async Task<Film?> MatchExternalIdsAsync(IHasProviderIds ids, CancellationToken token)
    {
        if (IsGeviScene(ids) || (string.IsNullOrWhiteSpace(ids.GetProviderId("Tmdb")) && string.IsNullOrWhiteSpace(ids.GetProviderId("Imdb"))))
            return null;
        return (await ManagedAsync(settings(), token))?.MatchExternalIds(ids);
    }

    private Task<LocalCatalog.Snapshot?> ManagedAsync(PluginConfiguration config, CancellationToken token) =>
        config.EnableWikidataIndex && index is not null ? index.GetAsync(token) : Task.FromResult<LocalCatalog.Snapshot?>(null);

    private string CatalogPath(PluginConfiguration config) =>
        string.IsNullOrWhiteSpace(config.CatalogFile) ? defaultCatalog : config.CatalogFile.Trim();

    [GeneratedRegex(@"\s*\((?<year>[0-9]{4})\)\s*$")]
    private static partial Regex HeadingYear();

    [GeneratedRegex(@"https?://(?:www\.)?iafd\.com/title\.rme/id=[0-9a-f-]{36}", RegexOptions.IgnoreCase)]
    private static partial Regex PermanentLink();

    internal static Film? ParseFilm(CatalogPage page, IafdReference requested)
    {
        var address = IafdReference.Parse(page.Address.AbsoluteUri);
        if (address is null)
            return null;
        var root = HtmlFields.Parse(page.Text);
        var heading = HtmlFields.Text(root.SelectSingleNode("//h1"));
        var labels = root.SelectNodes("//p[contains(concat(' ',normalize-space(@class),' '),' bioheading ')]");
        if (heading is null || labels is null)
            return null;

        HtmlNode? Value(params string[] names)
        {
            var label = labels.FirstOrDefault(p => names.Contains(HtmlFields.Text(p)?.TrimEnd(':'), StringComparer.OrdinalIgnoreCase));
            return label?.SelectSingleNode("following-sibling::*[1][self::p]");
        }

        var studio = Value("Studio", "Studios");
        var directors = Value("Director", "Directors");
        var release = Value("Release Date", "Release Dates", "Date of Release");
        if (studio is null && directors is null && release is null && Value("Minutes") is null)
            return null;

        var permalink = root.SelectSingleNode("//link[@rel='canonical']")?.GetAttributeValue("href", "")
            ?? root.SelectSingleNode("//meta[@property='og:url']")?.GetAttributeValue("content", "");
        var canonical = !string.IsNullOrWhiteSpace(permalink) && Uri.TryCreate(page.Address, permalink, out var link)
            ? IafdReference.Parse(link.AbsoluteUri)?.Uuid : null;
        if (canonical is null)
        {
            var note = root.Descendants("p").FirstOrDefault(p => p.InnerText.Contains("should be linked to", StringComparison.OrdinalIgnoreCase));
            if (note is not null)
            {
                var value = PermanentLink().Match(HtmlEntity.DeEntitize(note.InnerText + " " + note.SelectSingleNode("following-sibling::p[1]")?.InnerText));
                if (value.Success) canonical = IafdReference.Parse(value.Value)?.Uuid;
            }
        }
        var id = canonical ?? address.Uuid;
        if (id is null || (requested.Uuid is not null && id != requested.Uuid))
            return null;

        var yearMatch = HeadingYear().Match(heading);
        int? year = yearMatch.Success ? int.Parse(yearMatch.Groups["year"].Value, CultureInfo.InvariantCulture) : null;
        var title = HeadingYear().Replace(heading, "").Trim();
        if (title.Length == 0)
            return null;
        var releaseText = HtmlFields.Text(release);
        DateOnly? date = DateOnly.TryParseExact(releaseText, ["MMMM d, yyyy", "MMM d, yyyy", "yyyy-MM-dd"],
            CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var fullDate) ? fullDate : null;
        if (int.TryParse(releaseText, out var releaseYear) && releaseYear is >= 1000 and <= 9999)
            year = releaseYear;
        var castLinks = root.SelectNodes("//*[contains(concat(' ',normalize-space(@class),' '),' castbox ') or @id='castbox']//a[contains(@href,'person.rme')]");
        return new Film(id, title, date?.Year ?? year)
        {
            ReleaseDate = date,
            Studios = CreditNames(studio),
            Directors = CreditNames(directors),
            Cast = castLinks is null ? [] : HtmlFields.Names(castLinks),
            Overview = HtmlFields.Text(root.SelectSingleNode("//*[@id='synopsis']//*[contains(@class,'padded-panel')]"))
        };
    }

    private static string[] CreditNames(HtmlNode? value)
    {
        if (value is null) return [];
        var names = HtmlFields.Names(value.Descendants("a"));
        if (names.Length > 0) return names;
        var text = HtmlFields.Text(value);
        return text is null || text.StartsWith("no ", StringComparison.OrdinalIgnoreCase) ? [] : [text];
    }
}
