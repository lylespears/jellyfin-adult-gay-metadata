using System.Xml.Serialization;
using Jellyfin.MovieMetadata;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

// The original IAFD XML can be read directly during the first combined installation.
[XmlRoot("IafdConfiguration")]
public sealed class PluginConfiguration : BasePluginConfiguration
{
    public bool EnableGevi { get; set; } = true;
    public bool EnableIafd { get; set; } = true;
    public bool EnableWikidataIndex { get; set; } = true;
    public string CatalogFile { get; set; } = "";
    public bool EnableWebsiteLookup { get; set; }

    [XmlIgnore]
    public bool StandaloneGeviActive => Plugin.Instance?.StandaloneGeviActive == true;
}

public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    // Keeping IAFD's package ID gives installed copies a native Jellyfin update path.
    public const string PluginId = "5187a69e-723a-4a8c-971d-fe16082506e1";
    public const string DisplayName = "Gay Movie Metadata";
    private static readonly Guid StandaloneGeviId = new("9391f50e-8844-4e1a-bbdb-b7ac2fea74bc");
    internal static Plugin? Instance { get; private set; }
    internal bool StandaloneGeviActive { get; }

    public Plugin(IApplicationPaths paths, IXmlSerializer serializer, IPluginManager plugins, ILogger<Plugin> logger)
        : base(paths, serializer)
    {
        var standaloneGevi = plugins.Plugins.Where(p => p.Id == StandaloneGeviId).ToArray();
        // Loaded providers live until restart even if their plugin is removed through the dashboard.
        StandaloneGeviActive = standaloneGevi.Any(p => p.IsEnabledAndSupported);
        if (!File.Exists(ConfigurationFilePath))
        {
            var legacyXml = Path.Combine(paths.PluginConfigurationsPath, "Jellyfin.Plugin.IAFD.xml");
            var hasLegacyIafd = File.Exists(legacyXml) || plugins.Plugins.Any(p => p.Id == Id && p.Version.Major == 1);
            if (hasLegacyIafd || standaloneGevi.Length > 0)
            {
                var settings = new PluginConfiguration();
                if (File.Exists(legacyXml))
                {
                    try
                    {
                        settings = (PluginConfiguration?)serializer.DeserializeFromFile(typeof(PluginConfiguration), legacyXml)
                                   ?? throw new InvalidDataException("Empty IAFD configuration.");
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Xml.XmlException or InvalidDataException)
                    {
                        settings.EnableWebsiteLookup = false;
                        logger.LogWarning("Could not import standalone IAFD settings ({Reason}). Check the catalog path and website preference in Gay Movie Metadata", ex.GetType().Name);
                    }
                }
                settings.EnableGevi = StandaloneGeviActive;
                settings.EnableIafd = hasLegacyIafd;
                UpdateConfiguration(settings);
            }
        }
        Instance = this;
    }

    public override Guid Id => Guid.Parse(PluginId);
    public override string Name => DisplayName;
    public override string Description => "Movie metadata from GEVI and IAFD with independent source controls.";
    public IEnumerable<PluginPageInfo> GetPages() =>
        [
            new() { Name = "GayMovieMetadata", EmbeddedResourcePath = "Jellyfin.Plugin.GayMovieMetadata.Configuration.config.html" },
            new() { Name = "GayMovieMetadataIdentify.js", EmbeddedResourcePath = "Jellyfin.Plugin.GayMovieMetadata.Web.identify.js" },
            new() { Name = "GayMovieMetadataIdentify.css", EmbeddedResourcePath = "Jellyfin.Plugin.GayMovieMetadata.Web.identify.css" }
        ];

    internal static bool UseGevi() => Instance is { StandaloneGeviActive: false } plugin && plugin.Configuration.EnableGevi;
    internal static bool UseIafd() => Instance?.Configuration.EnableIafd == true;
}

public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        services.AddTransient<IStartupFilter, IdentifyWebStartup>();
        services.AddSingleton<WikidataIndex>();
        WikidataIndex.RegisterHttp(services);
        services.Configure<MvcOptions>(options => options.Conventions.Add(new IdentifySearchConvention()));
        CatalogHttp.Register(services, GeviMovieProvider.Client, GeviCatalog.Origin);
        CatalogHttp.Register(services, IafdMovieProvider.Client, IafdReference.Origin);
    }
}
