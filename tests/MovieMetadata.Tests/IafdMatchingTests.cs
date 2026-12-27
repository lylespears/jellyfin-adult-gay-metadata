using Jellyfin.MovieMetadata;
using Jellyfin.Plugin.GayMovieMetadata;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MovieMetadata.Tests;

public sealed class IafdMatchingTests
{
    private const string First = "90000000-0000-4000-8000-000000000001";
    private const string Second = "90000000-0000-4000-8000-000000000002";

    private static LocalCatalog.Row Row(string id, string title, string imdb, string tmdb) =>
        new(id, title, 1994, null, "Catalog synopsis", ["Catalog Studio"], ["Catalog Actor"], null, null)
        { TmdbIds = [tmdb], ImdbIds = [imdb], Aliases = ["Alternate " + title] };

    private static MovieInfo Known(string? tmdb = null, string? imdb = null, string? gevi = null)
    {
        var movie = new MovieInfo { Name = "First Film", Year = 1994 };
        if (tmdb is not null) movie.SetProviderId("Tmdb", tmdb);
        if (imdb is not null) movie.SetProviderId("Imdb", imdb);
        if (gevi is not null) movie.SetProviderId("GEVI", gevi);
        return movie;
    }

    [Fact]
    public void ExactExternalIdsMustBeUniqueAgreeAndBelongToAFilm()
    {
        var index = new LocalCatalog.Snapshot();
        index.Add(Row(First, "First Film", "tt1111111", "123"));
        index.Add(Row(Second, "Second Film", "tt2222222", "456"));
        Assert.Equal(First, index.MatchExternalIds(Known("123"))?.Id);
        Assert.Equal(First, index.MatchExternalIds(Known("00123", "TT1111111"))?.Id);
        Assert.Equal(First, index.MatchExternalIds(Known(imdb: "1111111"))?.Id);
        Assert.Null(index.MatchExternalIds(Known("123", "nm1111111")));
        Assert.Equal(Second, index.MatchExternalIds(Known(imdb: "tt2222222"))?.Id);
        Assert.Equal(First, index.MatchExternalIds(Known("123", "tt1111111", "1951"))?.Id);
        Assert.Null(index.MatchExternalIds(Known("123", "tt2222222")));
        Assert.Null(index.MatchExternalIds(Known("123", "tt0000000")));
        Assert.Null(index.MatchExternalIds(Known("123", gevi: "episode/1951")));
        index.Add(Row("90000000-0000-4000-8000-000000000003", "Duplicate reference", "tt3333333", "123"));
        Assert.Null(index.MatchExternalIds(Known("123")));
        Assert.Null(index.MatchExternalIds(Known("123", "tt1111111")));
        Assert.Equal(Second, index.MatchExternalIds(Known("456"))?.Id);
    }

    [Fact]
    public void AlternateTitleUsesTheSharedRankerAndReturnsOneCanonicalFilm()
    {
        var index = new LocalCatalog.Snapshot();
        index.Add(Row(First, "First Film", "tt1111111", "123") with { Aliases = ["Other Title", "Other Title!"] });
        var query = MovieSearch.Parse("Other Title (1994).mkv", 1994);
        var found = index.Find(query);
        Assert.True(found.IsComplete);
        Assert.Equal(First, Assert.Single(found.Films).Id);
        Assert.Equal("First Film", SmartMatcher.Rank(query, found).Automatic?.Title);
        Assert.Null(SmartMatcher.Rank(MovieSearch.Parse("Other Title (1993).mkv", 1993), found).Automatic);
    }

    private sealed class IndexedCatalog(LocalCatalog.Snapshot snapshot) : FilmCatalog(new CatalogHttp(new HttpClient(), NullLogger.Instance))
    {
        public override Task<Film?> LookupAsync(string input, CancellationToken token) =>
            Task.FromResult(IafdReference.Parse(input) is { } parsed ? snapshot.Find(parsed) : null);
        public override Task<FilmSearch> SearchAsync(string title, int? year, CancellationToken token) => Task.FromResult(snapshot.Search(title, year));
        internal override bool SupportsLookup(IHasProviderIds ids) => !IafdCatalog.IsGeviScene(ids);
        internal override Task<Film?> MatchExternalIdsAsync(IHasProviderIds ids, CancellationToken token) =>
            Task.FromResult(snapshot.MatchExternalIds(ids));
    }

    private sealed class Provider(FilmCatalog catalog) : MovieProvider("IAFD", catalog, () => true);

    [Fact]
    public async Task CrossReferenceProducesOnlyAnIdForRefreshAndTheSameIdentifyResult()
    {
        var index = new LocalCatalog.Snapshot();
        index.Add(Row(First, "First Film", "tt1111111", "123"));
        using var provider = new Provider(new IndexedCatalog(index));
        index.Add(Row(Second, "Second Film", "tt2222222", "456"));
        var conflict = Known("123");
        conflict.SetProviderId("IAFD", Second);
        Assert.False((await provider.GetMetadata(conflict, default)).HasMetadata);
        Assert.Equal(Second, conflict.GetProviderId("IAFD"));
        var item = Known("123", "tt1111111");
        item.Name = "Custom library title";
        item.IsAutomated = false;
        var hit = Assert.Single(await provider.GetSearchResults(item, default));
        Assert.Equal(First, hit.GetProviderId("IAFD"));
        Assert.Equal("123", hit.GetProviderId("Tmdb"));
        foreach (var refresh in new[] { item, Known("123", "tt1111111") })
        {
            if (refresh != item) refresh.SetProviderId("IAFD", First);
            var result = await provider.GetMetadata(refresh, default);
            Assert.True(result.HasMetadata && result.QueriedById);
            Assert.Equal(First, result.Item.GetProviderId("IAFD"));
            Assert.Null(result.Item.Name);
            Assert.Null(result.Item.Overview);
            Assert.Empty(result.People ?? []);
        }
        var wrong = Known("404");
        Assert.False((await provider.GetMetadata(wrong, default)).HasMetadata);
        wrong.IsAutomated = false;
        Assert.Single(await provider.GetSearchResults(wrong, default));
        var scene = Known("123", gevi:"episode/1951");
        scene.SetProviderId("IAFD", First);
        Assert.Empty(await provider.GetSearchResults(scene, default));
        Assert.False((await provider.GetMetadata(scene, default)).HasMetadata);
    }
}
