using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace Jellyfin.MovieMetadata;

public static partial class HtmlFields
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static HtmlNode Parse(string text)
    {
        var document = new HtmlDocument();
        document.LoadHtml(text);
        return document.DocumentNode;
    }

    public static string? Text(HtmlNode? node)
    {
        if (node is null)
            return null;
        var value = Whitespace().Replace(HtmlEntity.DeEntitize(node.InnerText), " ").Trim();
        return value.Length == 0 || value.ToLowerInvariant() is "?" or "unknown" or "none" or "no data" ? null : value;
    }

    public static string[] Names(IEnumerable<HtmlNode> nodes) =>
        nodes.Select(Text).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static bool IsSiteUrl(Uri uri, string host) =>
        uri.IsAbsoluteUri && uri.Scheme is "https" or "http" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host == host || uri.Host == "www." + host);
}
