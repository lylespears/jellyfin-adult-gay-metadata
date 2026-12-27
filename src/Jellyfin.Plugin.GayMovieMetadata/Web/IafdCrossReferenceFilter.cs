using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.GayMovieMetadata;

// Jellyfin's normal Identify Apply deliberately clears IDs and requests replacement metadata.
// An exact cross-reference on an already-identified movie only needs to attach one ID.
internal sealed class IafdCrossReferenceFilter(ILibraryManager library, IProviderManager providers,
    IAuthorizationContext identity, IAuthorizationService authorization, WikidataIndex index) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionArguments.TryGetValue("query", out var arg) && arg is RemoteSearchQuery<MovieInfo> query)
        {
            var completed = await next();
            if (query.ItemId != Guid.Empty && !string.IsNullOrWhiteSpace(query.SearchInfo?.GetProviderId("IAFD"))
                && completed.Exception is null && completed.Result is OkObjectResult { Value: IEnumerable<RemoteSearchResult> hits })
                await MarkVerifiedResultsAsync(context, query.ItemId, hits);
            return;
        }
        if (!context.ActionArguments.TryGetValue("searchResult", out var resultArg) || resultArg is not RemoteSearchResult { SearchProviderName: "IAFD" } result
            || !context.ActionArguments.TryGetValue("itemId", out var idArg) || idArg is not Guid itemId
            || result.GetProviderId("IAFD") is not { } supplied)
        {
            await next();
            return;
        }
        var user = await identity.GetAuthorizationInfo(context.HttpContext);
        var movie = library.GetItemById<Movie>(itemId, user.UserId);
        if (movie is null || !IafdLinkWriter.CanSave(movie, library, providers))
        {
            context.Result = new ConflictResult();
            return;
        }
        var expected = IafdReference.Parse(supplied)?.Uuid;
        var hasExternalId = !string.IsNullOrWhiteSpace(movie.GetProviderId("Tmdb")) || !string.IsNullOrWhiteSpace(movie.GetProviderId("Imdb"));
        var fromExistingIds = result.GetProviderId("Tmdb") is not null || result.GetProviderId("Imdb") is not null;
        if (expected is not null && hasExternalId)
        {
            var token = context.HttpContext.RequestAborted;
            var snapshot = await index.GetAsync(token);
            if (snapshot?.MatchExternalIds(movie)?.Id == expected)
            {
                var previous = movie.GetProviderId("IAFD");
                if (!string.IsNullOrWhiteSpace(previous))
                {
                    var saved = IafdReference.Parse(previous);
                    if (saved is null || (saved.Uuid ?? snapshot.Find(saved)?.Id) != expected)
                    {
                        context.Result = new ConflictResult();
                        return;
                    }
                }
                context.Result = await IafdLinkWriter.SaveAsync(library, providers, user.UserId, itemId,
                    expected, previous, token, current => index.Enabled && snapshot.MatchExternalIds(current)?.Id == expected);
                return;
            }
        }
        if (fromExistingIds)
        {
            // A cross-reference selected before an external ID was removed or changed must not start full Identify.
            context.Result = new ConflictResult();
            return;
        }
        await next();
    }

    private async Task MarkVerifiedResultsAsync(ActionExecutingContext context, Guid itemId, IEnumerable<RemoteSearchResult> hits)
    {
        var iafdHits = hits.Where(hit => hit.SearchProviderName == "IAFD").ToArray();
        if (iafdHits.Length == 0 || !index.Enabled
            || !(await authorization.AuthorizeAsync(context.HttpContext.User, Policies.RequiresElevation)).Succeeded) return;
        var user = await identity.GetAuthorizationInfo(context.HttpContext);
        var movie = library.GetItemById<Movie>(itemId, user.UserId);
        if (movie is null || !IafdLinkWriter.CanSave(movie, library, providers)) return;
        var tmdb = movie.GetProviderId("Tmdb");
        var imdb = movie.GetProviderId("Imdb");
        if (string.IsNullOrWhiteSpace(tmdb) && string.IsNullOrWhiteSpace(imdb)) return;
        var saved = new MovieInfo();
        if (!string.IsNullOrWhiteSpace(tmdb)) saved.SetProviderId("Tmdb", tmdb);
        if (!string.IsNullOrWhiteSpace(imdb)) saved.SetProviderId("Imdb", imdb);
        var snapshot = await index.GetAsync(context.HttpContext.RequestAborted);
        if (snapshot?.MatchExternalIds(saved) is not { } film) return;
        foreach (var hit in iafdHits.Where(hit => hit.GetProviderId("IAFD") == film.Id))
            foreach (var (key, value) in saved.ProviderIds)
                hit.SetProviderId(key, value);
    }
}
