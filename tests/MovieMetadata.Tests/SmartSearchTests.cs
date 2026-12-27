using Jellyfin.MovieMetadata;
using Jellyfin.Plugin.GayMovieMetadata;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MovieMetadata.Tests;

public sealed class SmartSearchTests
{
    private static readonly Film Night = new("1", "Night Shift", 2021)
    {
        Studios = ["Test Studio"], Cast = ["Alex North", "Sam West"]
    };
    private const string Filename = "Test Studio - Night Shift - Alex North & Sam West (2021) [1080p].mkv";

    [Theory]
    [InlineData("Night.Shift.2021.1080p.WEB-DL.x264.mkv", "Night Shift", 2021)]
    [InlineData("Night Shift 1080p (2021).mp4", "Night Shift", 2021)]
    [InlineData("Night Shift (2021-09-10).mkv", "Night Shift", 2021)]
    [InlineData("Night Shift - Part 2 (2021).mkv", "Night Shift - Part 2", 2021)]
    [InlineData("Class of 1984.mkv", "Class of 1984", null)]
    [InlineData("1917.mkv", "1917", null)]
    public void ParsesCommonFilenamesWithoutLosingTitleNumbers(string input, string title, int? year)
    {
        var query = MovieSearch.Parse(input, null);
        Assert.Equal(title, query.Text);
        Assert.Equal(year, query.Year);
    }

    [Fact]
    public void BothPathSeparatorsGiveFilenamePriorityAndGenericFilenamesFallBackToTheMovieName()
    {
        foreach (var path in new[] { "/private/media/" + Filename, @"D:\private\media\" + Filename })
        {
            var parsed = MovieSearch.From(new MovieInfo { Name = "Wrong display name", Path = path });
            Assert.Equal(("Test Studio", "Night Shift", 2021), (parsed.Studio, parsed.Titles[0], parsed.Year));
            Assert.Equal(["Alex North", "Sam West"], parsed.Cast);
        }
        Assert.Equal("Library Name", MovieSearch.From(new MovieInfo { Name = "Library Name", Path = "/movies/movie.mkv" }).Text);
    }

    private static SearchMatches Rank(string query, params Film[] films) =>
        SmartMatcher.Rank(MovieSearch.Parse(query, null), new(films, true));

    [Fact]
    public void CreditsDisambiguateButUnknownConflictingAndIncompleteEvidenceRequiresReview()
    {
        var other = Night with { Id = "2", Studios = ["Other Company"], Cast = ["Sam West"] };
        var result = Rank(Filename, other, Night);
        Assert.Equal(Night, result.Automatic);
        Assert.Equal([Night, other], result.Ranked);
        Assert.Null(Rank(Filename, Night, Night with { Id = "2" }).Automatic);
        Assert.Null(Rank(Filename, Night, Night with { Id = "2", Cast = [], Studios = [] }).Automatic);
        Assert.Null(Rank(Filename, other).Automatic);
        Assert.Null(Rank(Filename, Night with { Cast = ["Alex North"] }).Automatic);
        Assert.Null(Rank(Filename, Night with { Year = 1998 }).Automatic);
        Assert.Null(Rank(Filename, Night with { Studios = [], Cast = [] }).Automatic);
        Assert.Null(SmartMatcher.Rank(MovieSearch.Parse(Filename, 1998), new([Night], true)).Automatic);
        Assert.Null(SmartMatcher.Rank(MovieSearch.Parse(Filename, null), new([Night], false)).Automatic);
    }

    [Fact]
    public void InferredTitlesNeedIndependentEvidenceAndSequenceNumbersSurvive()
    {
        Assert.Equal(Night, Rank("Night Shift - Alex North & Sam West (2021)", Night).Automatic);
        Assert.Equal(Night, Rank("Test Studio - Night Shift (2021)", Night).Automatic);
        Assert.Equal(Night, Rank("Test.Studio.Night.Shift.Alex.North.Sam.West.2021.mkv", Night).Automatic);
        Assert.Null(Rank("Night Shift - Alex North & Unknown Performer (2021)", Night).Automatic);
        Assert.Null(Rank("Test Studio - Unknown - Alex North & Sam West (2021)", Night).Automatic);
        Assert.Null(Rank("Test Studio - Unknown - Alex North & Sam West (2021)", Night with { Title = "Test Studio" }).Automatic);
        Assert.Contains(Night, Rank("Test Studio - Alex North & Sam West (2021)", Night).Ranked);
        Assert.Null(Rank("Test Studio - Alex North & Sam West (2021)", Night).Automatic);
        Assert.Null(Rank("Test Studio - Night Shift - Part 2 - Alex North & Sam West (2021)", Night).Automatic);
        var actorTitle = Night with { Title = "Alex North and Sam West" };
        Assert.Null(Rank(actorTitle.Title, actorTitle, actorTitle with { Id = "2", Cast = [] }).Automatic);
    }

    [Fact]
    public void GeviStudioAndPerformerTablesPreserveTheSameSceneAndItsCredits()
    {
        const string link = "<a href='episode/1951'>Ennio Guardi &amp; Justin Conway Raw</a>";
        const string costar = "<a href='performer/69433'>Justin Conway</a>";
        const string actor = "<a href='performer/53147'>Ennio Guardi</a>";
        string Rows(params object[] cells) => System.Text.Json.JsonSerializer.Serialize(new { recordsFiltered = 1, data = new[] { cells } });
        var company = GeviCatalog.ParseEpisodes(Rows(0, "2013-08-10", link, actor + ", " + costar), true, "Badpuppy");
        var person = GeviCatalog.ParseEpisodes(Rows(0, "2013-08-10", link, "", "<a href='company/5248'>Badpuppy</a>", "", costar),
            false, "Ennio Guardi");
        foreach (var result in new[] { company, person })
        {
            var film = Assert.Single(result.Films);
            Assert.True(result.IsComplete);
            Assert.Equal(("episode/1951", 2013), (film.Id, film.Year));
            Assert.Equal(["Badpuppy"], film.Studios);
            Assert.Equal(["Ennio Guardi", "Justin Conway"], film.Cast.Order().ToArray());
        }
        Assert.False(GeviCatalog.ParseEpisodes(Rows(0, "2013", link.Replace("episode/", "video/"), ""), true, "Badpuppy").IsComplete);
    }

    private sealed class OpaqueFilename() : FilmCatalog(new CatalogHttp(new HttpClient(), NullLogger.Instance))
    {
        public override Task<FilmSearch> SearchAsync(string title, int? year, CancellationToken token) =>
            Task.FromResult(title == Night.Title ? new FilmSearch([Night], true) : FilmSearch.Empty);
        public override Task<Film?> LookupAsync(string id, CancellationToken token) => Task.FromResult<Film?>(Night);
    }

    [Fact]
    public async Task OpaqueFilenameCanUseLibraryNameOnScanWhileFilenameButtonHonorsExplicitChoice()
    {
        using var catalog = new OpaqueFilename();
        const string path = "/movies/Night Shift (2021)/rip67453.mkv";
        var scan = await SmartMatcher.FindAsync(catalog, new() { Path = path, Name = Night.Title, Year = 2021 }, default);
        Assert.Equal(Night, scan.Automatic);
        var filename = await SmartMatcher.FindAsync(catalog, new() { Path = path, Year = 2021 }, default);
        Assert.Empty(filename.Ranked);
        var name = await SmartMatcher.FindAsync(catalog, new() { Name = Night.Title, Year = 2021 }, default);
        Assert.Equal(scan.Automatic, name.Automatic);
    }

    private sealed class ChangedDetails() : FilmCatalog(new CatalogHttp(new HttpClient(), NullLogger.Instance))
    {
        public override Task<FilmSearch> SearchAsync(string title, int? year, CancellationToken token) =>
            Task.FromResult(new FilmSearch([Night], true));
        public override Task<Film?> LookupAsync(string id, CancellationToken token) =>
            Task.FromResult<Film?>(Night with { Title = "Other Film" });
    }

    [Fact]
    public async Task AChangedDetailRecordCannotBecomeAnAutomaticMatch()
    {
        using var catalog = new ChangedDetails();
        var result = await SmartMatcher.FindAsync(catalog, new() { Path = Filename }, default);
        Assert.Null(result.Automatic);
    }
}
