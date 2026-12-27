using System.Globalization;
using System.Text.RegularExpressions;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.MovieMetadata;

internal sealed partial class MovieSearch
{
    private MovieSearch(string text, int? year, bool conflictingYear)
    {
        Text = text;
        Year = year;
        ConflictingYear = conflictingYear;
        var parts = new List<string>();
        foreach (var part in PartSeparator().Split(text).Select(s => s.Trim()).Where(s => s.Length > 0))
        {
            if (parts.Count > 0 && Installment().IsMatch(part))
                parts[^1] += " - " + part;
            else
                parts.Add(part);
        }

        Parts = parts;
        var titles = new List<string>();
        if (parts.Count > 2)
            titles.Add(string.Join(" - ", parts.Skip(1).SkipLast(1)));
        titles.Add(text);
        if (parts.Count > 1)
            titles.AddRange(parts);
        Titles = titles.Where(s => FilmTitle.Normalize(s).Length > 0)
            .DistinctBy(FilmTitle.Normalize).Take(5).ToArray();
        Studio = parts.Count > 1 ? parts[0] : null;
        var castText = parts.LastOrDefault() ?? "";
        Cast = parts.Count > 1 || CastSeparator().IsMatch(castText)
            ? CastSeparator().Split(castText).Select(s => s.Trim()).Where(s => s.Length >= 2)
                .DistinctBy(FilmTitle.Normalize).Take(5).ToArray() : [];
    }

    internal string Text { get; }
    internal int? Year { get; }
    internal bool ConflictingYear { get; }
    internal IReadOnlyList<string> Parts { get; }
    internal IReadOnlyList<string> Titles { get; }
    internal string? Studio { get; }
    internal IReadOnlyList<string> Cast { get; }

    internal static MovieSearch From(MovieInfo info)
    {
        var filename = info.Path?.Replace('\\', '/').Split('/').LastOrDefault();
        var file = Parse(filename, info.Year);
        return file.Titles.Count != 0 && (!GenericFilename().IsMatch(file.Text) || string.IsNullOrWhiteSpace(info.Name))
            ? file : Parse(info.Name, info.Year);
    }

    internal static MovieSearch Parse(string? raw, int? knownYear)
    {
        var text = (raw ?? "").Trim();
        if (text.Length > 512) return new("", knownYear, false);
        text = VideoExtension().Replace(text, "");
        int? fileYear = null;
        // A release tag may sit on either side of the year.
        for (var pass = 0; pass < 2; pass++)
        {
            var year = ReleaseYear().Match(text);
            if (fileYear is null && year.Success && year.Index > 0)
            {
                var parsed = int.Parse(year.Groups["year"].Value, CultureInfo.InvariantCulture);
                var explicitYear = year.Value.Contains('(') || year.Value.Contains('[') || year.Value.Contains('.');
                if (explicitYear || (parsed <= DateTime.UtcNow.Year + 1 && (!knownYear.HasValue || parsed == knownYear)
                    && !YearInTitle().IsMatch(text[..year.Index])))
                {
                    fileYear = parsed;
                    text = text[..year.Index];
                }
            }
            text = QualitySuffix().Replace(text, "").Trim();
        }
        text = Spaces().Replace(text.Replace('.', ' ').Replace('_', ' '), " ").Trim(' ', '-', '–', '—');
        return new(text, fileYear ?? knownYear, fileYear.HasValue && knownYear.HasValue && fileYear != knownYear);
    }

    [GeneratedRegex(@"\.(?:mkv|mp4|m4v|mov|avi|wmv|webm|mpeg|mpg|m2ts|mts|ts|iso|strm|flv|vob|ogm|asf|3gp|divx)$", RegexOptions.IgnoreCase)]
    private static partial Regex VideoExtension();
    [GeneratedRegex(@"(?:[\s._\-\[\(]+)(?:2160[pi]|1080[pi]|720[pi]|480[pi]|4k|uhd|web[ ._-]?(?:dl|rip)|blu[ ._-]?ray|bd[ ._-]?rip|dvd[ ._-]?rip|remux|[xh][ ._-]?26[45]|hevc|av1)(?=$|[\s._\-\]\)]).*", RegexOptions.IgnoreCase)]
    private static partial Regex QualitySuffix();
    [GeneratedRegex(@"(?:\s*[\[(]|[\s._]+)(?<year>(?:18|19|20)\d{2})(?:[-.]\d{2}[-.]\d{2})?[\])]?$")]
    private static partial Regex ReleaseYear();
    [GeneratedRegex(@"\b(?:of|in|since|until|from|to)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex YearInTitle();
    [GeneratedRegex(@"\s+[-–—]\s+|\s*[–—]\s*")]
    private static partial Regex PartSeparator();
    [GeneratedRegex(@"^(?:part|pt\.?|volume|vol\.?|chapter|disc|disk|scene)\s+[\divxlcdm]+\b", RegexOptions.IgnoreCase)]
    private static partial Regex Installment();
    [GeneratedRegex(@"\s*(?:[&,;+]|\band\b)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex CastSeparator();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"^(?:movie|video|film|main|video ts|index|\d{1,3})$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericFilename();
}

internal sealed record SearchMatches(IReadOnlyList<Film> Ranked, Film? Automatic, bool FromExternalId = false, bool IsComplete = true);

// Only the hosted Web review requests this extra context. Its lifetime is one native Identify request.
internal sealed class ReviewMovieInfo : MovieInfo
{
    internal string Status { get; set; } = "Disabled";
    internal IReadOnlyDictionary<string, Film> Films { get; private set; } = new Dictionary<string, Film>();

    internal void Record(IReadOnlyList<Film> matches, bool complete = true)
    {
        Films = matches.ToDictionary(f => f.Id);
        Status = complete ? "Complete" : "Incomplete";
    }
}

internal static class SmartMatcher
{
    private sealed record Candidate(Film Film, int Score, int PossibleScore, bool Exact, bool Eligible);

    internal static async Task<SearchMatches> FindAsync(FilmCatalog catalog, MovieInfo info, CancellationToken token)
    {
        var query = MovieSearch.From(info);
        if (query.Titles.Count == 0)
            return new([], null);

        var found = await catalog.FindAsync(query, token);
        // Keep Jellyfin's normal folder/display-name lookup for an opaque unstructured filename.
        // An explicit Filename request supplies only Path. Ambiguous or incomplete searches never trigger a fallback.
        if (found.IsComplete && found.Films.Count == 0 && !query.ConflictingYear && query.Parts.Count == 1
            && !string.IsNullOrWhiteSpace(info.Path) && !string.IsNullOrWhiteSpace(info.Name))
        {
            var name = MovieSearch.Parse(info.Name, query.Year);
            if (name.Titles.Count > 0 && FilmTitle.Normalize(name.Text) != FilmTitle.Normalize(query.Text))
            {
                query = name;
                found = await catalog.FindAsync(query, token);
            }
        }
        var matches = Rank(query, found);
        if (matches.Automatic is not { } candidate) return matches;
        // Recheck the detail record against the entire shortlist before allowing either caller to use the match.
        var verified = await catalog.LookupAsync(candidate.Id, token);
        if (verified?.Id != candidate.Id) return matches with { Automatic = null };
        var final = Rank(query, found with { Films = found.Films.Select(f => f.Id == candidate.Id ? verified : f).ToArray() });
        return final.Automatic?.Id == candidate.Id ? final : final with { Automatic = null };
    }

    internal static SearchMatches Rank(MovieSearch query, FilmSearch found)
    {
        var ranked = found.Films.Select(f => Score(query, f)).Where(c => c.Score > 0)
            .OrderByDescending(c => c.Score).ThenBy(c => c.Film.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Film.Id, StringComparer.Ordinal).ToArray();
        var first = ranked.FirstOrDefault();
        var clear = found.IsComplete && !query.ConflictingYear && first is { Eligible: true }
            && !ranked.Skip(1).Any(c => c.Exact && c.PossibleScore + 12 > first.Score);
        return new(ranked.Take(50).Select(c => c.Film).ToArray(), clear ? first!.Film : null, IsComplete: found.IsComplete);
    }

    private static Candidate Score(MovieSearch query, Film film)
    {
        var best = ScoreTitle(query, film, FilmTitle.Normalize(film.Title));
        foreach (var alias in film.Aliases)
        {
            var candidate = ScoreTitle(query, film, FilmTitle.Normalize(alias));
            if (candidate.Score > best.Score || (candidate.Score == best.Score && candidate.Eligible && !best.Eligible))
                best = candidate;
        }
        return best;
    }

    private static Candidate ScoreTitle(MovieSearch query, Film film, string title)
    {
        var whole = title.Length > 0 && title == FilmTitle.Normalize(query.Text);
        var exact = whole || query.Titles.Any(t => FilmTitle.Normalize(t) == title);
        var input = " " + FilmTitle.Normalize(query.Text) + " ";
        var titlePhrase = " " + title + " ";
        var embedded = !exact && title.Length >= 4 && input.Contains(titlePhrase, StringComparison.Ordinal);
        var partial = embedded || (!exact && query.Titles.Any(t =>
            titlePhrase.Contains(" " + FilmTitle.Normalize(t) + " ", StringComparison.Ordinal)));
        var availableHints = whole ? "" : input.Replace(titlePhrase, " ", StringComparison.Ordinal);
        var studio = film.Studios.Any(s => HasCredit(availableHints, s, title));
        var cast = film.Cast.Count(a => HasCredit(availableHints, a, title));
        var explained = !whole && (exact || embedded) && (studio || cast > 0);
        if (explained)
        {
            var remainder = availableHints;
            foreach (var credit in film.Studios.Concat(film.Cast).OrderByDescending(s => s.Length))
                remainder = remainder.Replace(" " + FilmTitle.Normalize(credit) + " ", " ", StringComparison.Ordinal);
            explained = remainder.Replace(" AND ", " ", StringComparison.Ordinal).Trim().Length == 0;
        }
        var matchingYear = query.Year.HasValue && query.Year == film.Year;
        var compatibleYear = !query.Year.HasValue || matchingYear;
        var structured = !whole && query.Parts.Count > 1;
        var expectedCredits = query.Parts.Count >= 3 && FilmTitle.Normalize(query.Titles[0]) == title;
        var expectedStudio = expectedCredits && query.Studio is { } label
            && film.Studios.Any(s => FilmTitle.Normalize(s) == FilmTitle.Normalize(label));
        var missingActor = expectedCredits && query.Cast.Any(a => !film.Cast.Any(c => FilmTitle.Normalize(c) == FilmTitle.Normalize(a)));
        var wrongCredits = expectedCredits && ((film.Studios.Count > 0 && !expectedStudio) || (film.Cast.Count > 0 && missingActor));
        var eligible = compatibleYear && !wrongCredits
            && (whole || explained || (expectedCredits && (studio || cast > 0)));
        var score = (whole ? 100 : exact || explained ? 78 : partial ? 32 : 0)
            + (studio ? 18 : 0) + 12 * Math.Min(cast, 2) + (matchingYear ? 8 : 0)
            - (compatibleYear ? 0 : 36) - (wrongCredits ? 24 : 0);
        // An equally plausible record with unpublished credits still competes with a fully credited record.
        var unknown = (structured || embedded) && compatibleYear && !wrongCredits
            ? (film.Studios.Count == 0 ? 18 : 0) + (film.Cast.Count == 0 ? 12 * Math.Min(query.Cast.Count, 2) : 0) : 0;
        return new(film, exact || partial || cast > 0 || studio ? score : 0, score + unknown, exact || explained, eligible);
    }

    private static bool HasCredit(string input, string credit, string title)
    {
        var name = FilmTitle.Normalize(credit);
        return name.Length > 0 && name != title && input.Contains(" " + name + " ", StringComparison.Ordinal);
    }
}
