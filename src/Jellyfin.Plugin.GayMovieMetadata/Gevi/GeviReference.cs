using System.Globalization;
using Jellyfin.MovieMetadata;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed record GeviReference(string Number, bool IsScene)
{
    public string Path => (IsScene ? "episode/" : "video/") + Number;
    public string StoredId => IsScene ? Path : Number;

    public static string? CanonicalNumber(string value) =>
        ulong.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number.ToString(CultureInfo.InvariantCulture) : null;

    public static GeviReference? Parse(string input)
    {
        var value = input.Trim();
        if (CanonicalNumber(value) is { } bare)
            return new(bare, IsScene: false);

        if (value.StartsWith('/'))
        {
            value = value[1..];
        }
        else if (Uri.TryCreate(value, UriKind.Absolute, out var url))
        {
            if (!HtmlFields.IsSiteUrl(url, "gayeroticvideoindex.com"))
                return null;
            value = url.AbsolutePath[1..];
        }

        var parts = value.TrimEnd('/').Split('/');
        if (parts.Length != 2 || parts[0] is not ("video" or "episode") || CanonicalNumber(parts[1]) is not { } id)
            return null;
        return new(id, IsScene: parts[0] == "episode");
    }
}
