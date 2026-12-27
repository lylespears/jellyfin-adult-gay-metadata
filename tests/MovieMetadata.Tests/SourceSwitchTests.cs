using Jellyfin.MovieMetadata;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MovieMetadata.Tests;

public sealed class SourceSwitchTests
{
    private sealed class CountingCatalog() : FilmCatalog(new CatalogHttp(new HttpClient(), NullLogger.Instance))
    {
        public int Calls { get; private set; }
        public override Task<Film?> LookupAsync(string input, CancellationToken token)
        {
            Calls++;
            return Task.FromResult<Film?>(new Film(input, "Example", 1994));
        }
        public override Task<FilmSearch> SearchAsync(string title, int? year, CancellationToken token)
        {
            Calls++;
            return Task.FromResult(new FilmSearch([new Film("12", title, year)], true));
        }
    }

    private sealed class Provider(string key, FilmCatalog catalog, Func<bool> enabled)
        : MovieProvider(key, catalog, null!, enabled);
    private sealed class ExternalId(string key, Func<bool> enabled) : MovieExternalId(key, enabled)
    {
        protected override string FilmUrl(string input) => "https://example.org/film/" + input;
    }

    [Theory]
    [InlineData("GEVI")]
    [InlineData("IAFD")]
    public async Task GlobalSwitchControlsLookupsAndFieldsWithoutErasingSavedIds(string key)
    {
        var enabled = false;
        var catalog = new CountingCatalog();
        using var provider = new Provider(key, catalog, () => enabled);
        var field = new ExternalId(key, () => enabled);
        var movie = new Movie();
        movie.SetProviderId(key, "12");
        var lookup = new MovieInfo { Name = "Example" };
        Assert.Empty(await provider.GetSearchResults(lookup, default));
        Assert.False((await provider.GetMetadata(lookup, default)).HasMetadata);
        lookup.SetProviderId(key, "12");
        Assert.Empty(await provider.GetSearchResults(lookup, default));
        Assert.False((await provider.GetMetadata(lookup, default)).HasMetadata);
        Assert.False(field.Supports(movie));
        Assert.Empty(field.GetExternalUrls(movie));
        Assert.Equal(0, catalog.Calls);
        enabled = true;
        Assert.Single(await provider.GetSearchResults(lookup, default));
        Assert.True((await provider.GetMetadata(lookup, default)).HasMetadata);
        Assert.True(field.Supports(movie));
        Assert.Single(field.GetExternalUrls(movie));
        Assert.Equal(2, catalog.Calls);
        enabled = false;
        Assert.Empty(await provider.GetSearchResults(lookup, default));
        Assert.Equal(2, catalog.Calls);
        Assert.Equal("12", movie.GetProviderId(key));
    }
}
