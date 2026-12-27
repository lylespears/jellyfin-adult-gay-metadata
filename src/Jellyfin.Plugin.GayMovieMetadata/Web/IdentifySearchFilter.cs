using Jellyfin.MovieMetadata;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed class IdentifySearchConvention : IActionModelConvention
{
    public void Apply(ActionModel action)
    {
        if (action.Controller.ControllerName != "ItemLookup") return;
        if (action.ActionName is "GetMovieRemoteSearchResults" or "ApplySearchCriteria")
            action.Filters.Add(new TypeFilterAttribute(typeof(IafdLinkFilter)));
        if (action.ActionName == "GetMovieRemoteSearchResults")
            action.Filters.Add(new TypeFilterAttribute(typeof(IdentifySearchFilter)));
        if (action.ActionName is "GetMovieRemoteSearchResults" or "ApplySearchCriteria")
            action.Filters.Add(new TypeFilterAttribute(typeof(IafdCrossReferenceFilter)));
    }
}

internal sealed class IdentifySearchFilter(ILibraryManager library, IAuthorizationContext identity, IAuthorizationService authorization)
    : IAsyncActionFilter, IResultFilter
{
    private ReviewMovieInfo? _review;
    private string? _input;
    private string? _provider;
    private bool _byId;

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (!context.ActionArguments.TryGetValue("query", out var argument) || argument is not RemoteSearchQuery<MovieInfo> query
            || query.SearchInfo?.ProviderIds?.Remove("GayMovieMetadata.Search", out var choice) != true)
        {
            await next();
            return;
        }

        var mode = choice?.Split('/');
        if (mode is not [("GEVI" or "IAFD"), ("Name" or "Filename")] || query.ItemId == Guid.Empty)
        {
            context.Result = new BadRequestResult();
            return;
        }
        if (!(await authorization.AuthorizeAsync(context.HttpContext.User, Policies.RequiresElevation)).Succeeded)
        {
            context.Result = new ForbidResult();
            return;
        }
        var user = await identity.GetAuthorizationInfo(context.HttpContext);
        var movie = library.GetItemById<Movie>(query.ItemId, user.UserId);
        if (movie is null || movie.ExtraType is not null)
        {
            context.Result = new NotFoundResult();
            return;
        }

        var typedName = query.SearchInfo.Name;
        var explicitId = query.SearchInfo.GetProviderId(mode[0]);
        var useFilename = mode[1] == "Filename";
        var year = query.SearchInfo.Year;
        query.SearchProviderName = mode[0];
        query.IncludeDisabledProviders = false;
        if (context.HttpContext.Request.Query["gmmReview"] == "1")
        {
            _review = new ReviewMovieInfo();
            _provider = mode[0];
            _byId = !string.IsNullOrWhiteSpace(explicitId);
        }
        query.SearchInfo = _review ?? new MovieInfo();
        query.SearchInfo.IsAutomated = false;
        query.SearchInfo.Name = useFilename ? null : string.IsNullOrWhiteSpace(typedName) ? movie.Name : typedName;
        query.SearchInfo.Path = useFilename ? movie.Path : null;
        query.SearchInfo.Year = year ?? (useFilename || string.IsNullOrWhiteSpace(typedName) ? movie.ProductionYear : null);
        if (_review is not null)
            _input = _byId ? explicitId?.Trim() : useFilename ? Path.GetFileName(movie.Path?.Replace('\\', '/')) : query.SearchInfo.Name;
        if (!string.IsNullOrWhiteSpace(explicitId))
            query.SearchInfo.SetProviderId(mode[0], explicitId);
        if (mode[0] == "IAFD")
        {
            foreach (var key in new[] { "GEVI", "Tmdb", "Imdb" })
                if (movie.GetProviderId(key) is { Length: > 0 } value)
                    query.SearchInfo.SetProviderId(key, value);
        }
        await next();
    }

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (_review is null || _provider is null || context.Result is not OkObjectResult { Value: IEnumerable<RemoteSearchResult> hits }) return;

        // Run after the IAFD filters have verified cross-references or issued a link-only offer.
        // Keep the original result separate so Jellyfin receives exactly that object on Continue.
        var candidates = hits.Select(hit =>
        {
            var film = hit.GetProviderId(_provider) is { } id ? _review.Films.GetValueOrDefault(id) : null;
            return new { Result = hit, Title = film?.Title ?? hit.Name, Studios = film?.Studios, Cast = film?.Cast };
        }).ToArray();
        context.Result = new OkObjectResult(new { Input = _input, ById = _byId, _review.Status, Candidates = candidates });
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
