using System.Net;
using System.Text.Json;
using Jellyfin.MovieMetadata;
using Jellyfin.Plugin.GayMovieMetadata;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MovieMetadata.Tests;

public class CatalogTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private static CatalogHttp Transport(Handler handler, string origin = IafdReference.Origin) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(origin) }, NullLogger.Instance);

    private const string MovieWithArtwork = """
        <section id="data"><section><h1>Example Movie</h1>
        <table><tr><th>Released</th></tr><tr><td>2005</td></tr></table>
        <div id="coverContainer">
        <img src="images/Covers/Icons/2/video42b.jpg" image="images/Covers/2/video42b.jpg">
        <img src="images/Covers/Icons/2/video42.jpg" image='images/Covers/2/video42.jpg'subtitle="Cover">
        </div></section><div>Cast Credits</div><div>
        <a href="performer/17">First Actor</a><a href="performer/18">Second Actor</a>
        <a href="performer/19">Same Name</a><a href="performer/20">Same Name</a></div>
        <a href="performer/18"><img src="/images/Stars/performer101.jpg"></a>
        <a href="performer/17"><img src="/images/advert.jpg"></a>
        <p><span>Description source:</span>Catalog</p><div><p>A synopsis.</p><p>Another paragraph.</p></div>
        <div id="scenes">
        <div class="scene card"><div><span>Scene 1:</span> Opening</div>
        <div><a href="performer/18">Second Actor</a>, <a href="performer/17">First Actor</a></div>
        <div><div class="sceneText">One &amp; two.<br>Later.</div></div><div>Buy this scene</div></div>
        <div class="scene"><div><span>Scene 2:</span> Closing</div><div><a href="performer/17">First Actor</a></div>
        <div><div class="sceneText"><a href="episode/198"><img src="images/Episodes/episode198.jpg"></a></div></div></div>
        </div></section>
        """;

    [Fact]
    public async Task GeviIdentifyRefreshAndImageFetcherUseTheSameArtworkAndSceneBreakdown()
    {
        const string cover = GeviCatalog.Origin + "images/Covers/2/video42.jpg";
        const string portrait = GeviCatalog.Origin + "images/Stars/performer101.jpg";
        var handler = new Handler(request =>
        {
            Assert.Equal("/video/42", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.OK) { Content = new StringContent(MovieWithArtwork) };
        });
        using var provider = new GeviMovieProvider(new GeviCatalog(Transport(handler, GeviCatalog.Origin), NullLogger.Instance), () => true);
        var info = new MovieInfo();
        info.SetProviderId("GEVI", GeviCatalog.Origin + "video/42");
        var hit = Assert.Single(await provider.GetSearchResults(info, default));
        var result = await provider.GetMetadata(info, default);
        Assert.Equal("A synopsis.\n\nAnother paragraph.\n\nScene 1: Opening — Second Actor, First Actor\n\nOne & two.\n\nLater.\n\nScene 2: Closing — First Actor", result.Item.Overview);
        Assert.Equal(result.Item.Overview, hit.Overview);
        Assert.Equal(cover, hit.ImageUrl);
        var image = Assert.Single(await provider.GetImages(result.Item, default));
        Assert.Equal(("GEVI", ImageType.Primary, cover), (image.ProviderName, image.Type, image.Url));
        Assert.Equal(1, handler.Calls);
        Assert.Collection(result.People,
            first => { Assert.Equal("17", first.GetProviderId("GEVI")); Assert.Null(first.ImageUrl); },
            second => { Assert.Equal("18", second.GetProviderId("GEVI")); Assert.Equal(portrait, second.ImageUrl); },
            ambiguous => { Assert.Null(ambiguous.GetProviderId("GEVI")); Assert.Null(ambiguous.ImageUrl); });
    }

    [Fact]
    public async Task GeviLooksUpTheSavedPerformerAndRespectsTheSourceSwitch()
    {
        const string profile = """
            <div id="data"><section><h1>Actor</h1><img src="images/Covers/1/video5.jpg">
            <a href="performer/99"><img src="images/Stars/performer71.jpg"></a>
            <img src="images/Stars/performer91.jpg"></section></div>
            """;
        var handler = new Handler(request =>
        {
            Assert.Equal("/performer/17", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.OK) { Content = new StringContent(profile) };
        });
        bool enabled = true;
        using var provider = new GeviMovieProvider(new GeviCatalog(Transport(handler, GeviCatalog.Origin), NullLogger.Instance), () => enabled);
        var person = new Person { Name = "Actor" };
        person.SetProviderId("Tmdb", "17");
        Assert.Empty(await provider.GetImages(person, default));
        person.SetProviderId("GEVI", "17");
        enabled = false;
        Assert.Empty(await provider.GetImages(person, default));
        using var disabledImage = await provider.GetImageResponse(GeviCatalog.Origin + "images/Stars/performer91.jpg", default);
        Assert.Equal(HttpStatusCode.NotFound, disabledImage.StatusCode);
        Assert.Equal(0, handler.Calls);
        enabled = true;
        Assert.Equal(GeviCatalog.Origin + "images/Stars/performer91.jpg", Assert.Single(await provider.GetImages(person, default)).Url);
        Assert.Empty(await provider.GetImages(new Movie(), default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task GeviKeepsAnExistingDifferentPerformerWithTheSameName()
    {
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent(MovieWithArtwork) });
        using var provider = new GeviMovieProvider(new GeviCatalog(Transport(handler, GeviCatalog.Origin), NullLogger.Instance),
            () => true, name => name == "Second Actor" ? "300" : null);
        var info = new MovieInfo();
        info.SetProviderId("GEVI", "42");
        var result = await provider.GetMetadata(info, default);
        var actor = Assert.Single(result.People, p => p.Name == "Second Actor");
        Assert.Null(actor.GetProviderId("GEVI"));
        Assert.Null(actor.ImageUrl);
    }

    [Fact]
    public async Task GeviServesOnlyCatalogImageFilesWithAnImageContentType()
    {
        var handler = new Handler(request =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            response.Content.Headers.ContentType = new(request.RequestUri!.AbsolutePath.EndsWith("ok.jpg") ? "image/jpeg" : "text/html");
            return response;
        });
        using var provider = new GeviMovieProvider(new GeviCatalog(Transport(handler, GeviCatalog.Origin), NullLogger.Instance), () => true);
        foreach (var badUrl in new[] { "https://example.org/images/Stars/photo.jpg", GeviCatalog.Origin + "video/42", GeviCatalog.Origin + "images/logo.gif" })
        {
            using var rejected = await provider.GetImageResponse(badUrl, default);
            Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        }
        Assert.Equal(0, handler.Calls);
        using var html = await provider.GetImageResponse(GeviCatalog.Origin + "images/Stars/bad.jpg", default);
        Assert.Equal(HttpStatusCode.NotFound, html.StatusCode);
        using var image = await provider.GetImageResponse(GeviCatalog.Origin + "images/Covers/1/ok.jpg", default);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/jpeg", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 1, 2, 3 }, await image.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public void GeviCanUseSceneDetailsAloneAndFallsBackToTheFrontThumbnail()
    {
        var page = MovieWithArtwork.Replace("image='images/Covers/2/video42.jpg'", "image='https://example.org/poster.jpg'")
            .Replace("Description source:", "No synopsis");
        var film = GeviCatalog.ParseFilm(page, "42")!;
        Assert.StartsWith("Scene 1: Opening", film.Overview);
        Assert.Equal(GeviCatalog.Origin + "images/Covers/Icons/2/video42.jpg", film.PrimaryImageUrl);
        var scene = GeviCatalog.ParseScene(FilmTests.SceneHtml.Replace("A scene synopsis.",
            "<img src='images/Episodes/episode42b.jpg'>A scene synopsis."), "episode/42")!;
        Assert.Equal(GeviCatalog.Origin + "images/Episodes/episode42b.jpg", scene.PrimaryImageUrl);
        Assert.Equal("7", scene.ActorReferences["Scene Actor"].Id);
    }

    [Fact]
    public async Task GeviUsesTheExplicitRecordTypeAndOffersBothForASharedNumber()
    {
        const string movieHtml = "<section id='data'><section><h1>Same Title</h1><table><tr><th>Released</th></tr><tr><td>2009</td></tr></table></section></section>";
        var paths = new List<string>();
        var handler = new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            paths.Add(path);
            return path switch
            {
                "/episode/42" => new(HttpStatusCode.OK) { Content = new StringContent(FilmTests.SceneHtml) },
                "/video/42" => new(HttpStatusCode.OK) { Content = new StringContent(movieHtml) },
                _ => new(HttpStatusCode.NotFound)
            };
        });
        using var catalog = new GeviCatalog(Transport(handler, GeviCatalog.Origin), NullLogger.Instance);
        var scene = Assert.Single(await catalog.IdentifyByIdAsync(GeviCatalog.Origin + "episode/42", default));
        Assert.Equal("episode/42", scene.Id);
        Assert.Equal(["/episode/42"], paths);
        var movie = Assert.Single(await catalog.IdentifyByIdAsync(GeviCatalog.Origin + "video/42", default));
        Assert.Equal("42", movie.Id);
        Assert.Equal(["/episode/42", "/video/42"], paths);
        var matches = await catalog.IdentifyByIdAsync("042", default);
        Assert.Equal(["42", "episode/42"], matches.Select(f => f.Id));
        Assert.All(matches, film => Assert.Equal("Same Title", film.Title));
        Assert.Equal(["Same Title (movie)", "Same Title (scene)"], matches.Select(f => f.SearchLabel));
        var savedMovie = Assert.IsType<Film>(await catalog.LookupAsync("42", default));
        var savedScene = Assert.IsType<Film>(await catalog.LookupAsync("episode/42", default));
        Assert.Equal(("42", "Same Title", 2009), (savedMovie.Id, savedMovie.Title, savedMovie.Year));
        Assert.Equal(("episode/42", "Same Title", 2012), (savedScene.Id, savedScene.Title, savedScene.Year));
        Assert.Equal("episode/42", GeviReference.Parse(scene.Id)!.Path);
        Assert.Equal("video/42", GeviReference.Parse(movie.Id)!.Path);
    }

    [Fact]
    public async Task GeviDoesNotSubstituteASceneForASavedMovieOrFollowARedirectToAnotherType()
    {
        var handler = new Handler(request => request.RequestUri!.AbsolutePath switch
        {
            "/episode/7" => new(HttpStatusCode.OK) { Content = new StringContent(FilmTests.SceneHtml) },
            "/video/8" => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri("/episode/7", UriKind.Relative) } },
            _ => new(HttpStatusCode.NotFound)
        });
        using var catalog = new GeviCatalog(Transport(handler, GeviCatalog.Origin), NullLogger.Instance);
        Assert.Null(await catalog.LookupAsync("7", default));
        var scene = Assert.Single(await catalog.IdentifyByIdAsync("7", default));
        Assert.Equal(("episode/7", "Same Title"), (scene.Id, scene.Title));
        Assert.Empty(await catalog.IdentifyByIdAsync(GeviCatalog.Origin + "video/8", default));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "Denied")]
    [InlineData(HttpStatusCode.TooManyRequests, "Slow down")]
    [InlineData(HttpStatusCode.OK, "<title>Just a moment...</title>")]
    public async Task PausesTheSourceAfterAChallengeOrRateLimit(HttpStatusCode status, string text)
    {
        var handler = new Handler(_ => new HttpResponseMessage(status) { Content = new StringContent(text) });
        using var transport = Transport(handler);
        Assert.Null(await transport.GetAsync("title.rme/id=first", default));
        Assert.Null(await transport.GetAsync("title.rme/id=second", default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ConcurrentLookupsReuseThePreviousResponse()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("record") });
        using var transport = Transport(handler);
        var pages = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => transport.GetAsync("record", default)));
        Assert.All(pages, p => Assert.Equal("record", p!.Text));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task MissingRecordsAreCachedWithoutPausingOtherRecords()
    {
        var handler = new Handler(r => new HttpResponseMessage(r.RequestUri!.AbsolutePath == "/missing" ? HttpStatusCode.NotFound : HttpStatusCode.OK));
        using var transport = Transport(handler);
        Assert.Null(await transport.GetAsync("missing", default));
        Assert.Null(await transport.GetAsync("missing", default));
        Assert.NotNull(await transport.GetAsync("present", default));
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task LocalCatalogResolvesAliasesSearchesAndAtomicallyReloads()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "films.json");
            var handler = new Handler(_ => throw new InvalidOperationException("Unexpected website call"));
            var settings = new PluginConfiguration { EnableWebsiteLookup = false };
            using var catalog = new IafdCatalog(Transport(handler), NullLogger.Instance, path, () => settings);
            var row = new { id = FilmTests.Uuid, title = "Sample Film", releaseDate = "1994-06-12", cast = new[] { "Actor" }, legacyUrls = new[] { FilmTests.Legacy } };
            Assert.Null(await catalog.LookupAsync(row.id, default));
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new[] { row }));
            var fromUrl = await catalog.LookupAsync(FilmTests.Legacy, default);
            Assert.Equal(row.id, fromUrl!.Id);
            Assert.Equal(["Actor"], fromUrl.Cast);
            Assert.Equal(fromUrl, (await SmartMatcher.FindAsync(catalog, new() { Name = "Sample Film", Year = 1994 }, default)).Automatic);
            Assert.Empty((await catalog.SearchAsync("Sample Film", 2001, default)).Films);
            await File.WriteAllTextAsync(path, "[{}]");
            Assert.Equal(row.title, (await catalog.LookupAsync(row.id, default))!.Title);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new[] { row with { title = "Edited Title" } }));
            Assert.Equal("Edited Title", (await catalog.LookupAsync(row.id, default))!.Title);
            Assert.Null(await catalog.LookupAsync(Guid.NewGuid().ToString(), default));
            Assert.Equal(0, handler.Calls);
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
