using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.MovieMetadata;

public sealed record CatalogPage(Uri Address, string Text);

public sealed class CatalogHttp(HttpClient client, ILogger logger) : IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 16 * 1024 * 1024 });
    private readonly SemaphoreSlim _requests = new(1, 1);
    private DateTimeOffset _pausedUntil;
    private DateTimeOffset _nextRequest;

    public static void Register(IServiceCollection services, string name, string origin)
    {
        services.AddHttpClient(name, http =>
        {
            http.BaseAddress = new Uri(origin);
            http.Timeout = TimeSpan.FromSeconds(15);
            http.MaxResponseContentBufferSize = 4 * 1024 * 1024;
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"Jellyfin-{name}/1.0");
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        });
    }

    public async Task<CatalogPage?> GetAsync(string path, CancellationToken token)
    {
        var origin = client.BaseAddress!;
        var address = new Uri(origin, path);
        if (!SameOrigin(origin, address))
            return null;

        if (_cache.TryGetValue(path, out CatalogPage? cached))
            return cached;
        await _requests.WaitAsync(token);
        try
        {
            if (_cache.TryGetValue(path, out cached))
                return cached;
            if (_pausedUntil > DateTimeOffset.UtcNow)
                return null;

            for (int redirects = 0; redirects <= 3; redirects++)
            {
                var delay = _nextRequest - DateTimeOffset.UtcNow;
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, token);
                _nextRequest = DateTimeOffset.UtcNow.AddSeconds(1);
                using var response = await client.GetAsync(address, token);
                if ((int)response.StatusCode is >= 300 and < 400 &&
                    response.Headers.Location is { } location)
                {
                    address = new Uri(address, location);
                    if (!SameOrigin(origin, address))
                        return null;
                    continue;
                }

                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    logger.LogDebug("{Catalog} returned HTTP {Status} for a missing record", origin.Host, (int)response.StatusCode);
                    Store(path, null, TimeSpan.FromMinutes(2));
                    return null;
                }

                if (!response.IsSuccessStatusCode)
                {
                    var retry = response.Headers.RetryAfter;
                    var fallback = response.StatusCode == HttpStatusCode.Forbidden ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(1);
                    Pause(retry?.Date ?? DateTimeOffset.UtcNow.Add(retry?.Delta ?? fallback), $"HTTP {(int)response.StatusCode}");
                    return null;
                }

                var text = await response.Content.ReadAsStringAsync(token);
                if (response.Headers.Contains("cf-mitigated") || text.Contains("<title>Just a moment", StringComparison.OrdinalIgnoreCase))
                {
                    Pause(DateTimeOffset.UtcNow.AddMinutes(15), "access challenge");
                    return null;
                }

                var page = new CatalogPage(address, text);
                Store(path, page, TimeSpan.FromMinutes(10));
                return page;
            }

            logger.LogWarning("{Catalog} returned too many redirects", origin.Host);
            return null;
        }
        catch (HttpRequestException ex)
        {
            Pause(DateTimeOffset.UtcNow.AddMinutes(1), ex.HttpRequestError.ToString());
            return null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            Pause(DateTimeOffset.UtcNow.AddMinutes(1), "request timeout");
            return null;
        }
        finally
        {
            _requests.Release();
        }
    }

    internal async Task<HttpResponseMessage> GetImageAsync(Uri address, CancellationToken token)
    {
        if (!SameOrigin(client.BaseAddress!, address)) return new(HttpStatusCode.NotFound);
        // This client disables redirects. Reject login pages and other non-image responses.
        var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant()
            is "image/jpeg" or "image/png" or "image/webp" or "image/gif")
            return response;
        var status = (int)response.StatusCode >= 400 ? response.StatusCode : HttpStatusCode.NotFound;
        response.Dispose();
        return new(status);
    }

    private void Store(string key, CatalogPage? page, TimeSpan lifetime) =>
        _cache.Set(key, page, new MemoryCacheEntryOptions
        {
            Size = 256L + 2L * (key.Length + (page?.Text.Length ?? 0)),
            AbsoluteExpirationRelativeToNow = lifetime
        });

    private void Pause(DateTimeOffset until, string reason)
    {
        _pausedUntil = until;
        logger.LogWarning("{Catalog} lookup unavailable ({Reason}). Next request after {Until}", client.BaseAddress!.Host, reason, until);
    }

    private static bool SameOrigin(Uri origin, Uri address) =>
        address.Scheme == origin.Scheme && address.Host == origin.Host && address.Port == origin.Port && address.UserInfo.Length == 0;

    public void Dispose()
    {
        _cache.Dispose();
        _requests.Dispose();
        client.Dispose();
    }
}
