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

    private static CatalogHttp Transport(Handler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri(IafdReference.Origin) }, NullLogger.Instance);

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
            Assert.Equal(fromUrl, (await catalog.SearchAsync("Sample Film", 1994, default)).UniqueMatch("Sample Film", 1994));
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
