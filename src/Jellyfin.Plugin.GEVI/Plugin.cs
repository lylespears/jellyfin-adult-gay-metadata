using Jellyfin.MovieMetadata;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GEVI;

public sealed class Plugin(IApplicationPaths paths, IXmlSerializer serializer) : BasePlugin<BasePluginConfiguration>(paths, serializer)
{
    public const string Key = "GEVI";
    public const string PluginId = "9391f50e-8844-4e1a-bbdb-b7ac2fea74bc";
    public override Guid Id => Guid.Parse(PluginId);
    public override string Name => Key;
    public override string Description => "Movie metadata from the Gay Erotic Video Index.";
}

public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost) =>
        CatalogHttp.Register(services, Plugin.Key, GeviCatalog.Origin);
}

public sealed class GeviMovieProvider(IHttpClientFactory clients, ILogger<GeviMovieProvider> logger, ILibraryManager library)
    : MovieProvider(Plugin.Key, new GeviCatalog(new CatalogHttp(clients.CreateClient(Plugin.Key), logger), logger), library);

public sealed class GeviExternalId : MovieExternalId
{
    public GeviExternalId() : base(Plugin.Key) { }
    protected override string? FilmUrl(string input) =>
        GeviCatalog.ParseId(input) is { } id ? $"{GeviCatalog.Origin}video/{id}" : null;
}
