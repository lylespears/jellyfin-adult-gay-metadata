using System.Net;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.GayMovieMetadata;

public sealed class WikidataIndex
{
    internal const string ClientName = "GayMovieMetadata.Wikidata";
    private const int MaximumBytes = 32 * 1024 * 1024;
    private static readonly string RequestUrl = QueryHelpers.AddQueryString("https://query.wikidata.org/sparql",
        new Dictionary<string, string?> { ["query"] = WikidataRecords.Query, ["format"] = "json" });
    private readonly Func<HttpClient> _http;
    private readonly string _cachePath;
    private readonly Func<bool> _enabled;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private volatile LocalCatalog.Snapshot? _current;
    private bool _readDisk;
    private DateTimeOffset _retryColdAfter;
    private DateTimeOffset _serverRetryAfter;
    private int _attemptsCompleted;
    private ExceptionDispatchInfo? _lastFailure;

    public WikidataIndex(IHttpClientFactory clients, IApplicationPaths paths, ILogger<WikidataIndex> logger)
        : this(() => clients.CreateClient(ClientName), Path.Combine(paths.DataPath, "GayMovieMetadata", "wikidata-films-v1.json"),
            () => Plugin.Instance?.Configuration is { EnableIafd: true, EnableWikidataIndex: true }, logger)
    {
    }

    internal WikidataIndex(Func<HttpClient> http, string cachePath, Func<bool> enabled, ILogger logger)
    {
        _http = http;
        _cachePath = cachePath;
        _enabled = enabled;
        _logger = logger;
    }

    internal static void RegisterHttp(IServiceCollection services) =>
        services.AddHttpClient(ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(45);
            client.MaxResponseContentBufferSize = MaximumBytes;
            client.DefaultRequestHeaders.Accept.ParseAdd("application/sparql-results+json");
            var version = typeof(WikidataIndex).Assembly.GetName().Version;
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"Jellyfin-GayMovieMetadata/{version} (https://github.com/lylespears/jellyfin-adult-gay-metadata)");
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        });

    internal bool Enabled => _enabled();

    internal Task<LocalCatalog.Snapshot?> GetAsync(CancellationToken token) => LoadAsync(forceRefresh: false, token);
    internal Task RefreshAsync(CancellationToken token) => LoadAsync(forceRefresh: true, token);

    private async Task<LocalCatalog.Snapshot?> LoadAsync(bool forceRefresh, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Enabled) return null;
        if (!forceRefresh && _current is { } available) return available;

        var previousAttempts = Volatile.Read(ref _attemptsCompleted);
        await _refresh.WaitAsync(token);
        try
        {
            if (!Enabled) return null;
            if (!_readDisk)
            {
                _current = await ReadCacheAsync(token);
                _readDisk = true;
            }
            if (!Enabled) return null;
            if (previousAttempts != _attemptsCompleted)
            {
                if (forceRefresh) _lastFailure?.Throw();
                return _current;
            }
            if (!forceRefresh && _current is not null) return _current;
            var now = DateTimeOffset.UtcNow;
            if (!forceRefresh && now < _retryColdAfter) return _current;
            if (now < _serverRetryAfter)
            {
                if (forceRefresh) throw new HttpRequestException($"Wikidata requested waiting until {_serverRetryAfter:u} before retrying.");
                return _current;
            }
            try
            {
                var rows = await DownloadAsync(token);
                var next = Build(rows, token);
                if (!Enabled) return null;
                await SaveCacheAsync(rows, token);
                _current = next;
                _lastFailure = null;
                Interlocked.Increment(ref _attemptsCompleted);
                _retryColdAfter = default;
                _logger.LogInformation("Updated the Wikidata index for {Count} IAFD films", rows.Length);
                return Enabled ? next : null;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                // A library scan can call this provider for hundreds of items while the upstream is down.
                _retryColdAfter = DateTimeOffset.UtcNow.AddMinutes(30);
                _lastFailure = ExceptionDispatchInfo.Capture(ex);
                Interlocked.Increment(ref _attemptsCompleted);
                _logger.LogWarning("Wikidata film index refresh failed ({Reason}). Keeping the last usable index", ex.Message);
                if (forceRefresh) throw;
                return _current;
            }
        }
        finally
        {
            _refresh.Release();
        }
    }

    private async Task<LocalCatalog.Row[]> DownloadAsync(CancellationToken token)
    {
        using var client = _http();
        using var response = await client.GetAsync(RequestUrl, HttpCompletionOption.ResponseContentRead, token);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var retry = response.Headers.RetryAfter;
            if (retry?.Date is { } date) _serverRetryAfter = date;
            else if (retry?.Delta is { } delay) _serverRetryAfter = DateTimeOffset.UtcNow.Add(delay);
            throw new HttpRequestException($"Wikidata returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
        }
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.Equals(mediaType, "application/sparql-results+json", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Wikidata returned an unexpected content type.");
        using var stream = await response.Content.ReadAsStreamAsync(token);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        return WikidataRecords.Parse(document.RootElement, token);
    }

    private async Task<LocalCatalog.Snapshot?> ReadCacheAsync(CancellationToken token)
    {
        try
        {
            using var stream = new FileStream(_cachePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaximumBytes) throw new InvalidDataException("Oversized Wikidata cache.");
            var cached = await JsonSerializer.DeserializeAsync<CacheFile>(stream, cancellationToken: token);
            if (cached is not { Version: 1, Rows.Length: > 0 } || cached.Count != cached.Rows.Length)
                throw new InvalidDataException("Incomplete Wikidata cache.");
            return Build(cached.Rows, token);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            _logger.LogWarning("Could not read the saved Wikidata film index ({Reason})", ex.Message);
            return null;
        }
    }

    private async Task SaveCacheAsync(LocalCatalog.Row[] rows, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(_cachePath)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, new CacheFile(1, rows.Length, rows), cancellationToken: token);
                if (stream.Length > MaximumBytes) throw new InvalidDataException("Oversized Wikidata cache.");
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, _cachePath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug("Could not remove a temporary Wikidata cache file ({Reason})", ex.Message);
            }
        }
    }

    private static LocalCatalog.Snapshot Build(LocalCatalog.Row[] rows, CancellationToken token)
    {
        var result = new LocalCatalog.Snapshot();
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            result.Add(row ?? throw new InvalidDataException("Empty Wikidata cache entry."));
        }
        return result;
    }

    private static bool Recoverable(Exception ex) => ex is HttpRequestException or IOException or UnauthorizedAccessException
        or JsonException or InvalidDataException or OperationCanceledException;

    private sealed record CacheFile(int Version, int Count, LocalCatalog.Row[] Rows);
}
