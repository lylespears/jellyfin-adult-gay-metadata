using System.Text;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Jellyfin.Plugin.GayMovieMetadata;

// Jellyfin Web 12.4 has no extension point inside Identify. Decorate only its served HTML entry point.
// The stock pipeline still decides whether to serve the document, including redirects and access rules.
internal sealed class IdentifyWebStartup(IServerConfigurationManager settings, IConfiguration configuration) : IStartupFilter
{
    private const string Script = "<script defer src=\"ConfigurationPage?name=GayMovieMetadataIdentify.js\"></script>";

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        if (configuration.HostWebClient())
        {
            var web = settings.GetNetworkConfiguration().BaseUrl.TrimEnd('/') + "/web/";
            app.Use((context, inner) =>
            {
                var path = context.Request.Path.Value;
                return (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                    && (string.Equals(path, web, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(path, web + "index.html", StringComparison.OrdinalIgnoreCase))
                    ? ServeIndexAsync(context, inner) : inner(context);
            });
        }
        next(app);
    };

    private static async Task ServeIndexAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var response = context.Response;
        var original = response.Body;
        var method = request.Method;
        // The modified representation has different length and validators. Ask stock Web for the full index.
        string[] headers = ["Accept-Encoding", "Range", "If-Range", "If-None-Match", "If-Modified-Since"];
        var saved = headers.Where(request.Headers.ContainsKey).ToDictionary(h => h, h => request.Headers[h]);
        using var captured = new MemoryStream();
        try
        {
            foreach (var key in saved.Keys) request.Headers.Remove(key);
            request.Method = HttpMethods.Get;
            response.Body = captured;
            await next(context);
        }
        finally
        {
            response.Body = original;
            request.Method = method;
            foreach (var (key, value) in saved) request.Headers[key] = value;
        }

        if (!response.HasStarted && response.StatusCode == StatusCodes.Status200OK
            && response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
        {
            var html = Encoding.UTF8.GetString(captured.GetBuffer(), 0, checked((int)captured.Length));
            var end = html.LastIndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (end >= 0)
            {
                var modified = Encoding.UTF8.GetBytes(html.Insert(end, Script));
                response.ContentLength = modified.Length;
                response.Headers.Remove("ETag");
                response.Headers.Remove("Last-Modified");
                response.Headers.Remove("Accept-Ranges");
                response.Headers.CacheControl = "no-cache";
                if (!HttpMethods.IsHead(method)) await original.WriteAsync(modified, context.RequestAborted);
                return;
            }
        }
        if (!HttpMethods.IsHead(method))
        {
            captured.Position = 0;
            await captured.CopyToAsync(original, context.RequestAborted);
        }
    }
}
