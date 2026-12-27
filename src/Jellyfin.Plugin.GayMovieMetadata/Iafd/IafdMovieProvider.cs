using Jellyfin.MovieMetadata;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

public sealed class IafdMovieProvider(IHttpClientFactory clients, ILogger<IafdMovieProvider> logger, IApplicationPaths paths, WikidataIndex index)
    : MovieProvider(Key, new IafdCatalog(new CatalogHttp(clients.CreateClient(Client), logger), logger,
        Path.Combine(paths.PluginConfigurationsPath, "iafd-catalog.json"), () => Plugin.Instance!.Configuration, index), Plugin.UseIafd)
{
    internal const string Key = "IAFD";
    internal const string Client = "GayMovieMetadata.IAFD";
}

public sealed class IafdExternalId() : MovieExternalId(IafdMovieProvider.Key, Plugin.UseIafd)
{
    protected override string? FilmUrl(string input) =>
        IafdReference.Parse(input) is { } film ? IafdReference.Origin + film.Path : null;
}
