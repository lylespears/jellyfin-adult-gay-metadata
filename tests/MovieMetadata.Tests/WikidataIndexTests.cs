using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.GayMovieMetadata;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MovieMetadata.Tests;

public sealed class WikidataIndexTests
{
    private const string First = "90000000-0000-4000-8000-000000000001";
    private const string Second = "90000000-0000-4000-8000-000000000002";

    private static object Binding(string type, string value) => new { type, value };
    private static string Response(params (int Film, string Field, string Value)[] cells)
    {
        var rows = new List<object> { new { expected = Binding("literal", cells.Length.ToString()) } };
        foreach (var (film, field, value) in cells)
            rows.Add(new
            {
                film = Binding("uri", "http://www.wikidata.org/entity/Q" + film),
                field = Binding("literal", field),
                value = Binding("literal", value)
            });
        return JsonSerializer.Serialize(new { head = new { vars = new[] { "film", "field", "value", "expected" } }, results = new { bindings = rows } });
    }

    private static LocalCatalog.Row[] Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return WikidataRecords.Parse(document.RootElement, default);
    }

    [Fact]
    public void BuildsFilmRecordsAndSuppressesAmbiguousIdentityEvidence()
    {
        var records = Parse(Response(
            (1, "id", First), (1, "title", "River Road"), (1, "original", "River Road"),
            (1, "alias", "Road to the River"), (1, "year", "1994"), (1, "cast", "Test Actor"),
            (1, "studio", "Test Studio"), (1, "director", "Test Director"), (1, "tmdb", "12345"),
            (1, "imdb", "tt0123456"), (1, "legacy", "river+road/year=1994"), (2, "id", Second),
            (2, "original", "A Separate Film"), (2, "year", "1996"), (2, "year", "1997"),
            (2, "imdb", "tt0123456"), (2, "legacy", "River+Road/year=1994")));
        Assert.Collection(records.OrderBy(row => row.Id),
            first =>
            {
                Assert.Equal(("River Road", 1994), (first.Title, first.Year));
                Assert.Equal("Test Director", Assert.Single(first.Directors!));
                Assert.Equal("Test Studio", Assert.Single(first.Studios!));
                Assert.Equal("Test Actor", Assert.Single(first.Cast!));
                Assert.Equal("Road to the River", Assert.Single(first.Aliases!));
                Assert.Equal("12345", Assert.Single(first.TmdbIds!));
                Assert.Empty(first.ImdbIds!);
                Assert.Empty(first.LegacyUrls!);
            },
            second =>
            {
                Assert.Equal("A Separate Film", second.Title);
                Assert.Null(second.Year);
                Assert.Empty(second.ImdbIds!);
                Assert.Empty(second.LegacyUrls!);
            });
    }

    [Fact]
    public void OmitsSharedOrMultipleCanonicalIdsAndReadsOnlyVerifiedLegacyAliases()
    {
        const string third = "90000000-0000-4000-8000-000000000003";
        const string fourth = "90000000-0000-4000-8000-000000000004";
        var one = Assert.Single(Parse(Response(
            (1, "id", First), (1, "title", "Title A"), (2, "id", First), (2, "title", "Title B"),
            (3, "id", Second), (3, "id", third), (3, "title", "Title C"),
            (4, "id", fourth), (4, "title", "Test Film"), (4, "imdb", "nm1234567"), (4, "tmdb", "-2"),
            (4, "legacy", "invalid"), (4, "legacy", "test+film/year=1998"))));
        Assert.Equal(fourth, one.Id);
        Assert.Empty(one.ImdbIds!);
        Assert.Empty(one.TmdbIds!);
        Assert.Equal("https://www.iafd.com/title.rme/title=test+film/year=1998", Assert.Single(one.LegacyUrls!));
    }

    [Fact]
    public void IncompleteUnexpectedOrUnusableBulkResultsFailAsAUnit()
    {
        var sample = Response((1, "id", First), (1, "title", "Test Film"));
        Assert.Throws<InvalidDataException>(() => Parse(sample.Replace("\"value\":\"2\"", "\"value\":\"4\"")));
        Assert.Throws<InvalidDataException>(() => Parse(Response((1, "title", "Orphan"))));
        Assert.Throws<InvalidDataException>(() => Parse(Response((1, "id", First))));
        Assert.Throws<InvalidDataException>(() => Parse(sample.Replace("http://www.wikidata.org/entity/Q1", "https://example.org/1")));
        Assert.Throws<InvalidDataException>(() => Parse(sample.Replace(First, "invalid")));
        Assert.Throws<InvalidDataException>(() => Parse(sample.Replace("\"value\":\"title\"", "\"value\":\"other\"")));
        Assert.Throws<InvalidDataException>(() => Parse("{}"));
    }

    [Fact]
    public void AnImpreciseReleaseStatementDoesNotSupplyAMatchingYear()
    {
        var record = Assert.Single(Parse(Response((1, "id", First), (1, "title", "Test Film"),
            (1, "year", "1998"), (1, "year", "0"))));
        Assert.Null(record.Year);
    }

    [Fact]
    public void PrefersAnEnglishOriginalWhenTheEnglishLabelIsMissing()
    {
        var json = Response((1, "id", First), (1, "original", "La Route"), (1, "original", "The Road"))
            .Replace("\"value\":\"The Road\"", "\"value\":\"The Road\",\"xml:lang\":\"en-GB\"");
        var record = Assert.Single(Parse(json));
        Assert.Equal("The Road", record.Title);
        Assert.Equal("La Route", Assert.Single(record.Aliases!));
    }

    private sealed class Transport : HttpMessageHandler
    {
        internal int Requests;
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Reply { get; set; } =
            (_, _) => Task.FromResult(Json(Response((1, "id", First), (1, "title", "Test Film"), (1, "year", "1994"))));
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Requests);
            Assert.Equal("https://query.wikidata.org/sparql", request.RequestUri!.GetLeftPart(UriPartial.Path));
            Assert.Equal(WikidataRecords.Query, Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query)["query"].ToString());
            return Reply(request, token);
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/sparql-results+json")
    };

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("jellyfin-wikidata-test-");
        internal readonly Transport Source = new();
        internal bool Enabled = true;
        internal string Path => System.IO.Path.Combine(_folder.FullName, "index.json");
        internal WikidataIndex Open() => new(() => new HttpClient(Source, disposeHandler: false), Path, () => Enabled, NullLogger.Instance);
        public void Dispose()
        {
            Source.Dispose();
            _folder.Delete(true);
        }
    }

    [Fact]
    public async Task ColdStartIsCoalescedAndDisablingSkipsAllNetworkAccess()
    {
        using var fixture = new Fixture();
        var index = fixture.Open();
        fixture.Enabled = false;
        Assert.Null(await index.GetAsync(default));
        await index.RefreshAsync(default);
        Assert.Equal(0, fixture.Source.Requests);
        fixture.Enabled = true;
        var all = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => index.GetAsync(default)));
        Assert.NotNull(all[0]);
        Assert.All(all, result => Assert.Same(all[0], result));
        Assert.Equal(1, fixture.Source.Requests);
        fixture.Enabled = false;
        Assert.Null(await index.GetAsync(default));
        Assert.False(new WikidataRefreshTask(index).IsEnabled);
        Assert.Equal(1, fixture.Source.Requests);
    }

    [Fact]
    public async Task BadRefreshKeepsMemoryAndDiskAndRestartsOffline()
    {
        using var fixture = new Fixture();
        var index = fixture.Open();
        var previous = await index.GetAsync(default);
        var bytes = await File.ReadAllBytesAsync(fixture.Path);
        fixture.Source.Reply = (_, _) => Task.FromResult(Json(Response((1, "id", Second))));
        await Assert.ThrowsAsync<InvalidDataException>(() => index.RefreshAsync(default));
        Assert.Same(previous, await index.GetAsync(default));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(fixture.Path));
        var restored = await fixture.Open().GetAsync(default);
        Assert.Equal("Test Film", restored!.Find(IafdReference.Parse(First)!)!.Title);
        Assert.Null(restored.Find(IafdReference.Parse(Second)!));
        Assert.Equal(2, fixture.Source.Requests);
    }

    [Fact]
    public async Task AServerBackoffStopsManualAndColdRetries()
    {
        using var fixture = new Fixture();
        fixture.Source.Reply = (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(2));
            return Task.FromResult(response);
        };
        var index = fixture.Open();
        Assert.Null(await index.GetAsync(default));
        Assert.Null(await index.GetAsync(default));
        await Assert.ThrowsAsync<HttpRequestException>(() => index.RefreshAsync(default));
        Assert.Equal(1, fixture.Source.Requests);
        Assert.False(File.Exists(fixture.Path));
    }

    [Fact]
    public async Task ConcurrentRefreshersObserveOneFailureAndASeparateRefreshCanRetry()
    {
        using var fixture = new Fixture();
        var index = fixture.Open();
        var answer = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Source.Reply = (_, _) => answer.Task;
        var attempts = Enumerable.Range(0, 5).Select(_ => index.RefreshAsync(default)).ToArray();
        answer.SetResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
        foreach (var attempt in attempts)
            await Assert.ThrowsAsync<HttpRequestException>(() => attempt);
        Assert.Equal(1, fixture.Source.Requests);
        fixture.Source.Reply = (_, _) => Task.FromResult(Json(Response((1, "id", First), (1, "title", "Restored Film"))));
        await index.RefreshAsync(default);
        Assert.Equal(2, fixture.Source.Requests);
    }

    [Fact]
    public async Task ReadersUsePreviousGenerationDuringRefreshAndCancellationDoesNotPublish()
    {
        using var fixture = new Fixture();
        var index = fixture.Open();
        var first = await index.GetAsync(default);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Source.Reply = async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Json("");
        };
        using var cancel = new CancellationTokenSource();
        var refresh = index.RefreshAsync(cancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(first, await index.GetAsync(default).WaitAsync(TimeSpan.FromSeconds(3)));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh);
        Assert.Same(first, await index.GetAsync(default));
        fixture.Source.Reply = (_, _) => Task.FromResult(Json(Response((2, "id", Second), (2, "title", "New Catalog"))));
        await index.RefreshAsync(default);
        var updated = await fixture.Open().GetAsync(default);
        Assert.Null(updated!.Find(IafdReference.Parse(First)!));
        Assert.Equal("New Catalog", updated.Find(IafdReference.Parse(Second)!)!.Title);
    }
}
