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

namespace Jellyfin.Plugin.IAFD;

public sealed class IafdConfiguration : BasePluginConfiguration
{
    public string CatalogFile { get; set; } = "";
    public bool EnableWebsiteLookup { get; set; } = true;
}

public sealed class Plugin : BasePlugin<IafdConfiguration>, IHasWebPages
{
    public const string Key = "IAFD";
    public const string PluginId = "5187a69e-723a-4a8c-971d-fe16082506e1";
    internal static Plugin? Instance { get; private set; }
    public Plugin(IApplicationPaths paths, IXmlSerializer serializer) : base(paths, serializer) => Instance = this;
    public override Guid Id => Guid.Parse(PluginId);
    public override string Name => Key;
    public override string Description => "Movie metadata from IAFD film records and a local IAFD catalog.";
    public IEnumerable<PluginPageInfo> GetPages() =>
        [new PluginPageInfo { Name = Key, EmbeddedResourcePath = "Jellyfin.Plugin.IAFD.Configuration.config.html" }];
}

public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost) =>
        CatalogHttp.Register(services, Plugin.Key, IafdReference.Origin);
}

public sealed class IafdMovieProvider(IHttpClientFactory clients, ILogger<IafdMovieProvider> logger, ILibraryManager library, IApplicationPaths paths)
    : MovieProvider(Plugin.Key, new IafdCatalog(new CatalogHttp(clients.CreateClient(Plugin.Key), logger), logger,
        Path.Combine(paths.PluginConfigurationsPath, "iafd-catalog.json"), () => Plugin.Instance?.Configuration ?? new IafdConfiguration()), library);

public sealed class IafdExternalId : MovieExternalId
{
    public IafdExternalId() : base(Plugin.Key) { }
    protected override string? FilmUrl(string input) =>
        IafdReference.Parse(input) is { } film ? IafdReference.Origin + film.Path : null;
}
