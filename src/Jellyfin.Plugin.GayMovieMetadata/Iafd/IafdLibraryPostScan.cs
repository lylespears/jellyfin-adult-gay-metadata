using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

// Jellyfin can skip remote metadata providers on unchanged files. Backfill only exact public
// identifier mappings, including on existing movies, without triggering a metadata refresh.
public sealed class IafdLibraryPostScan(ILibraryManager library, IProviderManager providers, WikidataIndex index,
    ILogger<IafdLibraryPostScan> logger) : ILibraryPostScanTask
{
    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (!Plugin.UseIafd() || Plugin.Instance?.Configuration.EnableWikidataIndex != true) return;
        var snapshot = await index.GetAsync(cancellationToken);
        if (snapshot is null) return;
        // Jellyfin accepts older IMDb and TMDb spellings. Filter on provider presence in SQL,
        // then normalize the values with the same matcher as Identify. Capture IDs before writing.
        var query = new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie], IsLocked = false, IncludeExtras = false,
            HasTmdbId = true, ExcludeProviderIds = new() { ["IAFD"] = "" }
        };
        var ids = library.GetItemIds(query).ToHashSet();
        query.HasTmdbId = null;
        query.HasImdbId = true;
        ids.UnionWith(library.GetItemIds(query));
        int linked = 0, visited = 0;
        foreach (var batch in ids.Chunk(128))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!index.Enabled) break;
            foreach (var movie in library.GetItemList(new InternalItemsQuery { ItemIds = batch }).OfType<Movie>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!string.IsNullOrEmpty(movie.GetProviderId("IAFD")) || snapshot.MatchExternalIds(movie) is not { } film) continue;
                var result = await IafdLinkWriter.SaveAsync(library, providers, null, movie.Id, film.Id, null, cancellationToken,
                    current => index.Enabled && snapshot.MatchExternalIds(current)?.Id == film.Id);
                if (result is Microsoft.AspNetCore.Mvc.NoContentResult) linked++;
            }
            visited += batch.Length;
            progress.Report(100d * visited / ids.Count);
        }
        if (linked > 0) logger.LogInformation("Added IAFD film links to {Count} previously identified movies", linked);
    }
}
