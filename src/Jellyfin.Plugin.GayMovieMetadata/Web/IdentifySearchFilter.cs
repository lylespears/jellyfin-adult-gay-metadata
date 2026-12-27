using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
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
    : IAsyncActionFilter
{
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

        // Jellyfin's own search now selects this library's enabled provider, renders its results and confirms Apply.
        var typedName = query.SearchInfo.Name;
        var explicitId = query.SearchInfo.GetProviderId(mode[0]);
        var useFilename = mode[1] == "Filename";
        query.SearchProviderName = mode[0];
        query.IncludeDisabledProviders = false;
        query.SearchInfo = new MovieInfo
        {
            IsAutomated = false,
            Name = useFilename ? null : string.IsNullOrWhiteSpace(typedName) ? movie.Name : typedName,
            Path = useFilename ? movie.Path : null,
            Year = query.SearchInfo.Year ?? (useFilename || string.IsNullOrWhiteSpace(typedName) ? movie.ProductionYear : null)
        };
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
}
