using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.GayMovieMetadata;

internal static class IafdLinkWriter
{
    private static readonly SemaphoreSlim Writes = new(1);

    internal static string? NormalizeLink(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 2048) return null;
        if (IafdReference.CanonicalUuid(input) is { } uuid) return uuid;
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri)
            || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || IafdReference.Parse(input) is not { } reference) return null;

        var parts = uri.AbsolutePath.Trim('/').Split('/');
        // The optional filename on a legacy film link is only a display slug.
        if (reference.Uuid is not null) return parts.Length == 2 ? reference.Uuid : null;
        if (parts.Length == 4 && !parts[3].EndsWith(".htm", StringComparison.OrdinalIgnoreCase)
            && !parts[3].EndsWith(".html", StringComparison.OrdinalIgnoreCase)) return null;
        return IafdReference.Origin + reference.Path;
    }

    internal static bool CanSave(Movie movie, ILibraryManager library, IProviderManager providers)
        => Plugin.UseIafd() && !movie.IsLocked && movie.ExtraType is null && !IafdCatalog.IsGeviScene(movie)
            && providers.GetMetadataProviders<Movie>(movie, library.GetLibraryOptions(movie)).Any(provider => provider is IafdMovieProvider);

    internal static async Task<IActionResult> SaveAsync(
        ILibraryManager library, IProviderManager providers, Guid? userId, Guid itemId,
        string proposedId, string? expectedId, CancellationToken cancellationToken, Func<Movie, bool>? stillMatches = null)
    {
        if (itemId == Guid.Empty || userId == Guid.Empty || NormalizeLink(proposedId) is not { } normalized)
            return new BadRequestResult();

        await Writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var movie = userId.HasValue ? library.GetItemById<Movie>(itemId, userId.Value) : library.GetItemById<Movie>(itemId);
            if (movie is null) return new NotFoundResult();
            if (!CanSave(movie, library, providers) || stillMatches?.Invoke(movie) == false)
                return new ConflictResult();

            var previous = movie.GetProviderId(IafdMovieProvider.Key);
            if (previous == normalized) return new NoContentResult();
            if (previous != expectedId) return new ConflictResult();
            movie.SetProviderId(IafdMovieProvider.Key, normalized);
            try
            {
                await movie.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // LibraryManager can retain this object in its cache even after a failed save.
                if (movie.GetProviderId(IafdMovieProvider.Key) == normalized)
                {
                    if (previous is null) movie.RemoveProviderId(IafdMovieProvider.Key);
                    else movie.SetProviderId(IafdMovieProvider.Key, previous);
                }
                throw;
            }

            return new NoContentResult();
        }
        finally
        {
            Writes.Release();
        }
    }
}
