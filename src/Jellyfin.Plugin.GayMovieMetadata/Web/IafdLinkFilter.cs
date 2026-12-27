using System.Security.Cryptography;
using System.Text.Json;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal sealed class IafdLinkFilter(
    ILibraryManager library, IProviderManager providers, IAuthorizationContext identity,
    IAuthorizationService authorization, IDataProtectionProvider dataProtection) : IAsyncActionFilter
{
    private const string Marker = "GayMovieMetadata.IafdLink";
    private const string Label = "IAFD link only";
    private readonly ITimeLimitedDataProtector _tickets = dataProtection
        .CreateProtector("GayMovieMetadata.Identify.IafdLink.v1").ToTimeLimitedDataProtector();
    private sealed record Confirmation(Guid User, Guid Item, string Link, string? Previous);

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionArguments.TryGetValue("query", out var argument) && argument is RemoteSearchQuery<MovieInfo> query
            && query.SearchInfo?.ProviderIds?.Remove(Marker, out var command) == true)
        {
            if (command == "offer" && query.ItemId != Guid.Empty
                && query.SearchInfo.ProviderIds.All(kv => kv.Key == IafdMovieProvider.Key || string.IsNullOrWhiteSpace(kv.Value)
                    || (kv.Key == "GayMovieMetadata.Search" && kv.Value is "IAFD/Name" or "IAFD/Filename"))
                && IafdLinkWriter.NormalizeLink(query.SearchInfo.GetProviderId(IafdMovieProvider.Key)) is { } candidate)
            {
                await SearchAsync(context, next, query, candidate).ConfigureAwait(false);
                return;
            }
        }
        else if (context.ActionArguments.TryGetValue("searchResult", out var result) && result is RemoteSearchResult hit
            && (hit.SearchProviderName == Label || hit.ProviderIds?.ContainsKey(Marker) == true))
        {
            context.Result = await ConfirmAsync(context, hit).ConfigureAwait(false);
            return;
        }
        await next().ConfigureAwait(false);
    }

    private async Task SearchAsync(ActionExecutingContext context, ActionExecutionDelegate next,
        RemoteSearchQuery<MovieInfo> query, string candidate)
    {
        if (!(await authorization.AuthorizeAsync(context.HttpContext.User, Policies.RequiresElevation).ConfigureAwait(false)).Succeeded)
        {
            context.Result = new ForbidResult();
            return;
        }
        var user = (await identity.GetAuthorizationInfo(context.HttpContext).ConfigureAwait(false)).UserId;
        if (user == Guid.Empty)
        {
            context.Result = new ForbidResult();
            return;
        }
        var movie = library.GetItemById<Movie>(query.ItemId, user);
        if (movie is null)
        {
            context.Result = new NotFoundResult();
            return;
        }

        var previous = movie.GetProviderId(IafdMovieProvider.Key);
        query.IncludeDisabledProviders = false;
        query.SearchProviderName = IafdMovieProvider.Key;
        var completed = await next().ConfigureAwait(false);
        if (completed.Exception is not null || completed.Result is not OkObjectResult { Value: IEnumerable<RemoteSearchResult> hits }
            || hits.Any() || !IafdLinkWriter.CanSave(movie, library, providers)) return;

        // The unchanged native form carries its real item ID through search and confirmation, including from a library grid.
        var proof = _tickets.Protect(JsonSerializer.Serialize(new Confirmation(user, query.ItemId, candidate, previous)), TimeSpan.FromMinutes(10));
        var description = $"Save IAFD link {candidate} for {movie.Name}.";
        if (previous is not null && previous != candidate) description += $" This replaces the current IAFD link {previous}.";
        var offer = new RemoteSearchResult { Name = description, SearchProviderName = Label };
        offer.SetProviderId(Marker, proof);
        completed.Result = new OkObjectResult(new[] { offer });
    }

    private async Task<IActionResult> ConfirmAsync(ActionExecutingContext context, RemoteSearchResult hit)
    {
        // The native Apply action already requires elevation. A marked action must never fall through to its full refresh.
        if (!context.ActionArguments.TryGetValue("itemId", out var id) || id is not Guid itemId || hit.SearchProviderName != Label
            || hit.GetProviderId(Marker) is not { Length: > 0 and <= 24000 } proof) return new BadRequestResult();
        Confirmation? confirmation;
        try
        {
            confirmation = JsonSerializer.Deserialize<Confirmation>(_tickets.Unprotect(proof));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        {
            return new ConflictObjectResult("This Identify confirmation has expired or is invalid. Search again.");
        }
        var user = (await identity.GetAuthorizationInfo(context.HttpContext).ConfigureAwait(false)).UserId;
        if (confirmation is null || user == Guid.Empty || confirmation.User != user || confirmation.Item != itemId)
            return new ForbidResult();
        return await IafdLinkWriter.SaveAsync(library, providers, user, itemId, confirmation.Link, confirmation.Previous,
            context.HttpContext.RequestAborted).ConfigureAwait(false);
    }
}
