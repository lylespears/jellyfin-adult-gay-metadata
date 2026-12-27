using System.Net;
using System.Text.Json;
using Jellyfin.MovieMetadata;
using Jellyfin.Plugin.GayMovieMetadata;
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
        Assert.Equal(["Same Title (movie)", "Same Title (scene)"], matches.Select(f => f.Title));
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
