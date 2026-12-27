using System.Globalization;
using Jellyfin.MovieMetadata;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed record IafdReference(string Path, string? Uuid)
{
    public const string Origin = "https://www.iafd.com/";

    public static string? CanonicalUuid(string value) =>
        Guid.TryParseExact(value.Trim(), "D", out var uuid) && uuid != Guid.Empty ? uuid.ToString("D") : null;

    public static IafdReference? Parse(string input)
    {
        var value = input.Trim();
        if (CanonicalUuid(value) is { } bare)
            return new IafdReference("title.rme/id=" + bare, bare);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !HtmlFields.IsSiteUrl(uri, "iafd.com"))
            return null;
        var parts = uri.AbsolutePath.Trim('/').Split('/');
        if (parts.Length < 2 || !parts[0].Equals("title.rme", StringComparison.OrdinalIgnoreCase))
            return null;
        if (parts[1].StartsWith("id=", StringComparison.OrdinalIgnoreCase) && CanonicalUuid(parts[1][3..]) is { } id)
            return new IafdReference("title.rme/id=" + id, id);

        if (parts.Length is < 3 or > 4 || !parts[1].StartsWith("title=", StringComparison.OrdinalIgnoreCase)
            || !parts[2].StartsWith("year=", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(parts[2].AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var year) || year is < 1000 or > 9999)
            return null;
        var title = Uri.UnescapeDataString(parts[1][6..].Replace('+', ' ')).Trim();
        if (title.Length is 0 or > 512 || title.Any(char.IsControl))
            return null;
        var slug = Uri.EscapeDataString(title).Replace("%20", "+", StringComparison.Ordinal);
        return new IafdReference($"title.rme/title={slug}/year={year}", null);
    }
}
