using Jellyfin.MovieMetadata;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

public sealed class GeviMovieProvider(IHttpClientFactory clients, ILogger<GeviMovieProvider> logger, ILibraryManager library)
    : MovieProvider(Key, new GeviCatalog(new CatalogHttp(clients.CreateClient(Client), logger), logger), library, Plugin.UseGevi)
{
    internal const string Key = "GEVI";
    internal const string Client = "GayMovieMetadata.GEVI";
}

public sealed class GeviExternalId() : MovieExternalId(GeviMovieProvider.Key, Plugin.UseGevi)
{
    protected override string? FilmUrl(string input) =>
        GeviCatalog.ParseId(input) is { } id ? $"{GeviCatalog.Origin}video/{id}" : null;
}
