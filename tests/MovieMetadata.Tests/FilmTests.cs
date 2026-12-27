using Jellyfin.MovieMetadata;
using Jellyfin.Plugin.GayMovieMetadata;
using Xunit;

namespace MovieMetadata.Tests;

public class FilmTests
{
    [Theory]
    [InlineData(" 1951 ", "1951")]
    [InlineData("https://gayeroticvideoindex.com/video/1951?source=library#film", "1951")]
    [InlineData("https://www.gayeroticvideoindex.com/video/1951/", "1951")]
    [InlineData("1951x", null)]
    [InlineData("0", null)]
    [InlineData("https://gayeroticvideoindex.com/episode/1951", "episode/1951")]
    [InlineData("https://www.gayeroticvideoindex.com/episode/0042/?from=identify#record", "episode/42")]
    [InlineData("episode/42", "episode/42")]
    [InlineData("/episode/42", "episode/42")]
    [InlineData("video/42", "42")]
    [InlineData("//example.org/episode/42", null)]
    [InlineData("episode/0", null)]
    [InlineData("episode/42/99", null)]
    [InlineData("https://example.org/episode/42", null)]
    [InlineData("https://example.org@gayeroticvideoindex.com/episode/42", null)]
    [InlineData("https://gayeroticvideoindex.com/performer/1951", null)]
    [InlineData("https://example.com/video/1951", null)]
    public void GeviKeepsMovieAndSceneIdentitiesDistinct(string value, string? expected) =>
        Assert.Equal(expected, GeviReference.Parse(value)?.StoredId);

    internal const string SceneHtml = """
        <div id="data"><nav><a href="company/3">Navigation</a></nav><section><h1>Same Title</h1><div>
        <div><div><a href="company/2">Scene Studio</a></div><div><span>Date:</span> 2012-07-11</div>
        <table><thead><tr><td>Performer</td></tr></thead><tbody><tr><td><a href="performer/7">Scene Actor</a></td></tr></tbody></table>
        <div>Found in this movie:</div><div><a href="/video/17">Parent Film</a></div></div>
        <div><div class="text-justify wideCols-1"><p>A scene synopsis.</p></div></div></div></section></div>
        """;

    [Fact]
    public void GeviMapsTheScenesOwnDateAndCredits()
    {
        var film = Assert.IsType<Film>(GeviCatalog.ParseScene(SceneHtml, "episode/42"));
        Assert.Equal("episode/42", film.Id);
        Assert.Equal("Same Title", film.Title);
        Assert.Equal(new DateOnly(2012, 7, 11), film.ReleaseDate);
        Assert.Equal(2012, film.Year);
        Assert.Equal(["Scene Studio"], film.Studios);
        Assert.Equal(["Scene Actor"], film.Cast);
        Assert.Empty(film.Directors);
        Assert.Equal("A scene synopsis.", film.Overview);
        var yearOnly = Assert.IsType<Film>(GeviCatalog.ParseScene(SceneHtml.Replace("2012-07-11", "2012"), "episode/42"));
        Assert.Equal(2012, yearOnly.Year);
        Assert.Null(yearOnly.ReleaseDate);
        Assert.Null(GeviCatalog.ParseScene("<div id='data'><section><h1>Error</h1><div>Record unavailable</div></section></div>", "episode/42"));
    }

    internal const string Uuid = "77f125ae-5a13-4e8e-ae37-e9ffd665cfb3";
    internal const string Legacy = "https://www.iafd.com/title.rme/title=sample+film/year=1994/sample_film.htm";

    [Theory]
    [InlineData(Uuid, "title.rme/id=" + Uuid)]
    [InlineData("https://www.iafd.com/title.rme/id=" + Uuid + "/sample.htm", "title.rme/id=" + Uuid)]
    [InlineData(Legacy, "title.rme/title=sample+film/year=1994")]
    [InlineData("https://iafd.com/title.rme/title=sample%20film/year=1994/", "title.rme/title=sample+film/year=1994")]
    [InlineData("https://www.iafd.com/person.rme/id=" + Uuid, null)]
    [InlineData("https://example.org/title.rme/id=" + Uuid, null)]
    [InlineData("https://www.iafd.com/title.rme/title=sample/year=unknown", null)]
    [InlineData("00000000-0000-0000-0000-000000000000", null)]
    public void IafdRecognizesFilmReferences(string value, string? path) => Assert.Equal(path, IafdReference.Parse(value)?.Path);

    private static Film? Auto(FilmSearch found, string title, int? year) =>
        SmartMatcher.Rank(MovieSearch.Parse(title, year), found).Automatic;

    [Fact]
    public void AutoMatchRequiresACompleteUnambiguousExactTitleAndCompatibleYear()
    {
        var first = new Film("1", "One: Film", 1994);
        var remake = new Film("2", "One Film", 2001);
        var sequel = new Film("3", "One Film 2", 1994);
        var candidates = new FilmSearch([first, remake, sequel], true);
        Assert.Equal(first, Auto(candidates, "one.film", 1994));
        Assert.Equal(sequel, Auto(candidates, "One Film 2", null));
        Assert.Null(Auto(candidates, "One Film", null));
        Assert.Null(Auto(candidates, "One Film", 1995));
        Assert.Null(Auto(candidates, "One", null));
        Assert.Null(Auto(candidates with { IsComplete = false }, "One Film", 1994));
    }

    [Fact]
    public void GeviSearchKeepsCanonicalIdsFiltersYearAndDetectsPartialPages()
    {
        const string data = """
            {"recordsFiltered":3,"data":[
                [0,"<a href='/video/5'>Test &amp; More</a>","2001"],
                [0,"<a href='/video/6'>Test &amp; More</a>","1994"]]}
            """;
        var search = GeviCatalog.ParseSearch(data, 1994);
        Assert.False(search.IsComplete);
        Assert.Equal(new Film("6", "Test & More", 1994), Assert.Single(search.Films));
        Assert.Null(Auto(search, "Test & More", 1994));
        Assert.True(GeviCatalog.ParseSearch(data.Replace("Filtered\":3", "Filtered\":2"), 1994).IsComplete);
        Assert.Empty(GeviCatalog.ParseSearch(data.Replace("/video/", "/episode/"), 1994).Films);
    }

    [Fact]
    public void GeviMapsFilmCreditsAndKeepsStudioIndependentOfDistributor()
    {
        const string html = """
            <section id="data"><nav><a href="performer/7">Navigation</a></nav>
            <section><h1>Sample &amp; Co</h1><table><tr><th>Distributor</th><th>Released</th><th>Length</th></tr>
            <tr><td>Other Company</td><td>1994</td><td>72</td></tr></table>
            <div>Studio:</div><div><a href="company/10">Film Studio</a></div>
            <a href="director/1">A Director</a></section>
            <div>Cast Credits</div><div><a href="performer/5">An Actor</a><a href="performer/5">An Actor</a></div>
            <p><span>Description source:</span>Catalog</p><div>A sample.</div></section>
            """;
        var film = Assert.IsType<Film>(GeviCatalog.ParseFilm(html, "42"));
        Assert.Equal("Sample & Co", film.Title);
        Assert.Equal(1994, film.Year);
        Assert.Null(film.ReleaseDate);
        Assert.Equal(["Film Studio"], film.Studios);
        Assert.Equal(["An Actor"], film.Cast);
        Assert.Equal(["A Director"], film.Directors);
        Assert.Equal("A sample.", film.Overview);
        Assert.Empty(GeviCatalog.ParseFilm(html.Replace("Studio:</div>", "Label:</div>"), "42")!.Studios);
        Assert.Null(GeviCatalog.ParseFilm("<h1>Record unavailable</h1>", "42"));
    }

    [Fact]
    public void IafdRequiresAFilmAndCanonicalIdentityOnLegacyLookup()
    {
        var legacy = IafdReference.Parse(Legacy)!;
        var address = new Uri(Legacy);
        var body = $"""
            <html><head><link rel="canonical" href="/title.rme/id={Uuid}"></head><body><h1>Sample Film (1994)</h1>
            <p class="bioheading">Release Date</p><p class="biodata">June 12, 1994</p>
            <p class="bioheading">Director</p><p class="biodata"><a href="person.rme/id=1">Director Name</a></p>
            <p class="bioheading">Studio</p><p class="biodata">Film Studio</p>
            <div class="castbox"><p><a href="/person.rme/id=2">Performer Name</a></p></div></body></html>
            """;
        var film = Assert.IsType<Film>(IafdCatalog.ParseFilm(new CatalogPage(address, body), legacy));
        Assert.Equal(Uuid, film.Id);
        Assert.Equal("Sample Film", film.Title);
        Assert.Equal(new DateOnly(1994, 6, 12), film.ReleaseDate);
        Assert.Equal(["Performer Name"], film.Cast);
        Assert.Equal(["Director Name"], film.Directors);
        Assert.Null(IafdCatalog.ParseFilm(new CatalogPage(address, body.Replace(Uuid, "unknown")), legacy));
        Assert.Null(IafdCatalog.ParseFilm(new CatalogPage(address, body), IafdReference.Parse(Guid.NewGuid().ToString())!));
        Assert.Null(IafdCatalog.ParseFilm(new CatalogPage(address, "<h1>Just a moment</h1>"), legacy));
    }
}
