using System.Net;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Jellyfin.MovieMetadata;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed partial class GeviCatalog
{
    private static readonly Uri Site = new(Origin);

    [GeneratedRegex(@"\A/images/(?<directory>Covers|Stars|Episodes)/(?:[\w-]+/)*[\w-]+\.(?:jpg|jpeg|png|webp|gif)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ImagePath();

    private static Uri? ImageAddress(string? value, string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(Site, value, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !HtmlFields.IsSiteUrl(uri, Site.Host)
            || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;
        var match = ImagePath().Match(uri.AbsolutePath);
        if (!match.Success || (directory is not null && !match.Groups["directory"].Value.Equals(directory, StringComparison.OrdinalIgnoreCase)))
            return null;
        return new Uri(Site, uri.AbsolutePath);
    }

    private static string? FirstImage(IEnumerable<HtmlNode> images, string directory) =>
        images.Select(node => ImageAddress(node.GetAttributeValue("src", ""), directory))
            .FirstOrDefault(url => url is not null)?.AbsoluteUri;

    private static string? MovieCover(HtmlNode? header, string id)
    {
        var covers = header?.SelectSingleNode(".//*[@id='coverContainer']");
        if (covers is null) return null;
        var images = covers.Descendants("img").Select(node =>
                ImageAddress(node.GetAttributeValue("image", ""), "Covers") ?? ImageAddress(node.GetAttributeValue("src", ""), "Covers"))
            .OfType<Uri>().ToArray();
        // GEVI publishes front and back in the same gallery; its front file is video<ID>.
        var front = images.FirstOrDefault(url => Path.GetFileNameWithoutExtension(url.AbsolutePath)
            .Equals("video" + id, StringComparison.OrdinalIgnoreCase));
        return (front ?? images.FirstOrDefault(url => !Path.GetFileNameWithoutExtension(url.AbsolutePath)
            .Equals("video" + id + "b", StringComparison.OrdinalIgnoreCase)))?.AbsoluteUri;
    }

    private static Dictionary<string, ActorReference> ActorReferences(HtmlNode? cast, HtmlNode page)
    {
        var references = new Dictionary<string, ActorReference>(StringComparer.OrdinalIgnoreCase);
        if (cast is null) return references;
        // The photo filename can use a completely different number from the performer's page.
        var portraits = page.Descendants("a").Where(link => link.Descendants("img").Any())
            .Select(link => (Id: Reference(link.GetAttributeValue("href", ""), "performer"), Url: FirstImage(link.Descendants("img"), "Stars")))
            .Where(photo => photo.Id is not null && photo.Url is not null).ToLookup(photo => photo.Id, photo => photo.Url);
        var credits = cast.Descendants("a")
            .Select(link => (Name: HtmlFields.Text(link), Id: Reference(link.GetAttributeValue("href", ""), "performer")))
            .Where(credit => credit.Name is not null && credit.Id is not null)
            .GroupBy(credit => credit.Name!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in credits)
        {
            var id = group.First().Id!;
            if (group.All(credit => credit.Id == id))
                references.Add(group.Key, new ActorReference(id, portraits[id].FirstOrDefault()));
        }
        return references;
    }

    internal async Task<string?> PerformerPortraitAsync(string id, CancellationToken token)
    {
        if (GeviReference.CanonicalNumber(id) is not { } number) return null;
        var page = await Http.GetAsync("performer/" + number, token);
        if (page is null || Reference(page.Address.AbsoluteUri, "performer") != number) return null;
        var profile = HtmlFields.Parse(page.Text).SelectSingleNode("//*[@id='data']/section[.//h1]");
        if (profile is null) return null;
        var images = profile.Descendants("img").Where(image => !image.Ancestors("a").Any(link =>
            Reference(link.GetAttributeValue("href", ""), "performer") is { } linkedId && linkedId != number));
        return FirstImage(images, "Stars");
    }

    internal Task<HttpResponseMessage> DownloadImageAsync(string url, CancellationToken token) =>
        ImageAddress(url) is { } uri ? Http.GetImageAsync(uri, token) : Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
}
