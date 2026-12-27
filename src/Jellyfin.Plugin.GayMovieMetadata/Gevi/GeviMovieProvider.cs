using Jellyfin.MovieMetadata;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

public sealed class GeviMovieProvider(IHttpClientFactory clients, ILogger<GeviMovieProvider> logger)
    : MovieProvider(Key, new GeviCatalog(new CatalogHttp(clients.CreateClient(Client), logger), logger), Plugin.UseGevi)
{
    internal const string Key = "GEVI";
    internal const string Client = "GayMovieMetadata.GEVI";
}

public sealed class GeviExternalId() : MovieExternalId(GeviMovieProvider.Key, Plugin.UseGevi)
{
    protected override string? FilmUrl(string input) =>
        GeviReference.Parse(input) is { } reference ? GeviCatalog.Origin + reference.Path : null;
}
