using System.Text;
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

    public static string? Text(HtmlNode? node) => node is null ? null : Clean(node.InnerText);

    private static string? Clean(string text)
    {
        var value = Whitespace().Replace(HtmlEntity.DeEntitize(text), " ").Trim();
        return value.Length == 0 || value.ToLowerInvariant() is "?" or "unknown" or "none" or "no data" ? null : value;
    }

    public static string? Paragraphs(HtmlNode? node)
    {
        if (node is null) return null;
        var lines = new List<string>();
        var line = new StringBuilder();
        void EndLine()
        {
            if (line.Length > 0 && Clean(line.ToString()) is { } text) lines.Add(text);
            line.Clear();
        }
        void Read(HtmlNode part)
        {
            if (part is HtmlTextNode text) { line.Append(text.Text); return; }
            if (part.NodeType != HtmlNodeType.Element || part.Name is "script" or "style") return;
            var block = part.Name is "br" or "p" or "div" or "li";
            if (block) EndLine();
            foreach (var child in part.ChildNodes) Read(child);
            if (block) EndLine();
        }
        Read(node);
        EndLine();
        return lines.Count > 0 ? string.Join("\n\n", lines) : null;
    }

    public static string[] Names(IEnumerable<HtmlNode> nodes) =>
        nodes.Select(Text).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static bool IsSiteUrl(Uri uri, string host) =>
        uri.IsAbsoluteUri && uri.Scheme is "https" or "http" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host == host || uri.Host == "www." + host);
}
