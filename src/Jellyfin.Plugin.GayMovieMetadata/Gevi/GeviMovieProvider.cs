using Jellyfin.MovieMetadata;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

public sealed class GeviMovieProvider : MovieProvider, IRemoteImageProvider
{
    internal const string Key = "GEVI";
    internal const string Client = "GayMovieMetadata.GEVI";
    private readonly GeviCatalog _catalog;

    public GeviMovieProvider(IHttpClientFactory clients, ILogger<GeviMovieProvider> logger, ILibraryManager library)
        : this(new GeviCatalog(new CatalogHttp(clients.CreateClient(Client), logger), logger), Plugin.UseGevi,
            name => library.GetPerson(name)?.GetProviderId(Key)) { }

    internal GeviMovieProvider(GeviCatalog catalog, Func<bool> enabled, Func<string, string?>? savedActorId = null)
        : base(Key, catalog, enabled, savedActorId) => _catalog = catalog;

    public bool Supports(BaseItem item) => Enabled && (item is Movie { ExtraType: null } or Person);

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [ImageType.Primary];

    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        if (!Supports(item) || item.GetProviderId(Key) is not { Length: > 0 } id) return [];
        var image = item is Person
            ? await _catalog.PerformerPortraitAsync(id, cancellationToken)
            : (await _catalog.LookupAsync(id, cancellationToken))?.PrimaryImageUrl;
        return image is not null && Enabled
            ? [new RemoteImageInfo { ProviderName = Name, Type = ImageType.Primary, Url = image }]
            : [];
    }

    public override Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) =>
        Enabled ? _catalog.DownloadImageAsync(url, cancellationToken) : base.GetImageResponse(url, cancellationToken);
}

public sealed class GeviExternalId() : MovieExternalId(GeviMovieProvider.Key, Plugin.UseGevi)
{
    protected override string? FilmUrl(string input) =>
        GeviReference.Parse(input) is { } reference ? GeviCatalog.Origin + reference.Path : null;
}

public sealed class GeviPerformerExternalId : IExternalId, IExternalUrlProvider
{
    public string Name => GeviMovieProvider.Key;
    public string Key => Name;
    public string ProviderName => Name;
    public ExternalIdMediaType? Type => ExternalIdMediaType.Person;
    public bool Supports(IHasProviderIds item) => item is Person && Plugin.UseGevi();

    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        if (Supports(item) && item.GetProviderId(Key) is { } value && GeviReference.CanonicalNumber(value) is { } id)
            yield return GeviCatalog.Origin + "performer/" + id;
    }
}
