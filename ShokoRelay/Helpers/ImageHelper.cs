using Newtonsoft.Json;
using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Image.Options;

namespace ShokoRelay.Helpers;

#region Data Models

/// <summary>DTO describing an image for the dashboard and Plex endpoints.</summary>
public sealed class ImageInfo
{
    /// <summary>Alternate text for the image.</summary>
    [JsonProperty("alt")]
    public string Alt { get; init; } = "";

    /// <summary>The type of image (e.g., coverPoster, background).</summary>
    [JsonProperty("type")]
    public string Type { get; init; } = "";

    /// <summary>The fully qualified URL to the image.</summary>
    [JsonProperty("url")]
    public string Url { get; init; } = "";
}

#endregion

/// <summary>Utilities for generating image URLs and arrays suitable for Plex metadata and the web dashboard.</summary>
public static class ImageHelper
{
    #region URL Generation

    /// <summary>Construct a full URL for the given image.</summary>
    /// <param name="image">Image metadata object.</param>
    /// <param name="forceRemote">If true, forces the returned URL to point to the remote CDN (TMDB/AniDB), bypassing the local Shoko Server API.</param>
    /// <returns>A full URL string.</returns>
    public static string GetImageUrl(IImage image, bool forceRemote = false) =>
        forceRemote && !string.IsNullOrEmpty(image.ResourceID) && ImageManager?.GetTemplateUrlForSource(image.Source) is { Length: > 0 } template
            ? string.Format(template, template.EndsWith("/{0}", StringComparison.Ordinal) ? image.ResourceID.Replace('\\', '/').TrimStart('/') : image.ResourceID.Replace('\\', '/'))
            : $"{ServerBaseUrl}/api/v3/Image/{image.ID}";

    #endregion

    #region Image Builders

    /// <summary>Maps a file extension to its corresponding MIME content type for collection poster images.</summary>
    /// <param name="extension">The file extension string.</param>
    /// <returns>A MIME type string or null if unsupported.</returns>
    public static string? GetMimeType(string extension) => !string.IsNullOrWhiteSpace(extension) && PlexConstants.LocalMediaAssets.Artwork.TryGetValue(extension, out var mime) ? mime : null;

    /// <summary>Filters and returns only enabled, desired, and locally available images from the supplied entity.</summary>
    /// <param name="entity">The Shoko metadata entity.</param>
    /// <param name="type">The image type to retrieve.</param>
    /// <returns>A collection of available images.</returns>
    public static IEnumerable<IImage> GetAvailableImages(this IWithImages entity, ImageEntityType type)
    {
        var options = new ImageFilteringOptions
        {
            ImageType = type,
            IsEnabled = true,
            IsAvailable = true,
        };

        // Strictly prevent inherited series-level images from being returned for TMDB seasons
        if (entity is ISeason season && season.ID.Source == MetadataSource.TMDB)
            options.LinkedEntityImages = false;

        var images = entity.GetImages(options).ToList();

        // Exclude Plex-synced generated thumbnails from episode metadata responses so TMDB Thumbnails remain distinct
        if (entity is IEpisode && type == ImageEntityType.Backdrop)
            images = [.. images.Where(image => image.CrossReference?.Source != ServiceRegistration.RelayPlexSource)];

        if (entity is ISeries)
        {
            // Push TMDB Season type posters to the end of the array to prioritize TMDB Series posters
            images = [.. images.OrderBy(image => image.CrossReference?.EntityID.EntityType == MetadataEntityType.Season ? 1 : 0)];

            // Reverse AniDB images to prioritize the newest posters in their original positions
            var anidbReversed = new Queue<IImage>(images.Where(image => image.Source == MetadataSource.AniDB).Reverse());
            images = [.. images.Select(image => image.Source == MetadataSource.AniDB ? anidbReversed.Dequeue() : image)];
        }

        return images;
    }

    /// <summary>Gets the entity's own preferred available image for the specified type without inheriting from linked entities.</summary>
    /// <param name="entity">The Shoko metadata entity.</param>
    /// <param name="type">The image type to retrieve.</param>
    /// <returns>The entity's own preferred image, or <c>null</c> if none is explicitly set.</returns>
    public static IImage? GetPreferredOwnImage(this IWithImages? entity, ImageEntityType type) =>
        entity
            ?.GetImages(
                new ImageFilteringOptions
                {
                    ImageType = type,
                    IsPreferred = true,
                    IsEnabled = true,
                    IsAvailable = true,
                    LinkedEntityImages = false,
                }
            )
            .FirstOrDefault();

    /// <summary>Gets Shoko's preferred image for the specified type, including inherited preferred images from linked entries.</summary>
    /// <param name="entity">The Shoko metadata entity.</param>
    /// <param name="type">The image type to retrieve.</param>
    /// <returns>The preferred image, or <c>null</c> if none is explicitly set.</returns>
    public static IImage? GetPreferredImageIncludingInherited(this IWithImages? entity, ImageEntityType type) => MetadataPriority.GetPreferredImage(entity, type);

    /// <summary>Gets Shoko's preferred image for the specified type, falling back to the first available Shoko image when none is marked preferred.</summary>
    /// <param name="entity">The Shoko metadata entity.</param>
    /// <param name="type">The image type to retrieve.</param>
    /// <returns>The preferred or first available Shoko image, or <c>null</c> if none exists.</returns>
    public static IImage? GetShokoPreferredOrAvailableImage(this IWithImages? entity, ImageEntityType type) =>
        MetadataPriority.GetPreferredImage(entity, type) ?? MetadataPriority.GetOtherShokoImage(entity, type) ?? entity?.GetAvailableImages(type).FirstOrDefault();

    /// <summary>Gets the URL of Shoko's preferred image, falling back to the first available Shoko image when none is marked preferred.</summary>
    /// <param name="entity">The Shoko metadata entity.</param>
    /// <param name="type">The image type to retrieve.</param>
    /// <param name="forceRemote">If true, forces the returned URL to point to the remote CDN.</param>
    /// <returns>The resolved image URL, or <c>null</c> if none exists.</returns>
    public static string? GetShokoPreferredOrAvailableImageUrl(this IWithImages? entity, ImageEntityType type, bool forceRemote = false) =>
        entity.GetShokoPreferredOrAvailableImage(type) is { } image ? GetImageUrl(image, forceRemote) : null;

    /// <summary>Gets the URL of the preferred image for the entity based on the language setting.</summary>
    /// <param name="entity">The Shoko metadata entity.</param>
    /// <param name="type">The image type to retrieve.</param>
    /// <param name="languageSetting">The prioritized language setting string used only after Shoko preferred images are absent.</param>
    /// <param name="forceRemote">If true, forces the returned URL to point to the remote CDN.</param>
    /// <returns>The URL of the preferred image, or null if none exists.</returns>
    public static string? GetPreferredImageUrl(this IWithImages entity, ImageEntityType type, string languageSetting, bool forceRemote = false) =>
        MetadataPriority.ResolveImage(entity, type, languageSetting) is { } image ? GetImageUrl(image, forceRemote) : null;

    /// <summary>Filters and orders images so an explicit Shoko preferred image stays first, then language fallbacks.</summary>
    /// <param name="images">The collection of images to filter.</param>
    /// <param name="imageLanguage">The prioritized language setting string.</param>
    /// <param name="addEveryImage">Whether to include all images or only preferred ones.</param>
    /// <param name="preferredImage">Optional preferred image resolved through <c>GetPreferredImageForType()</c>.</param>
    /// <returns>A filtered and ordered collection of images.</returns>
    public static IEnumerable<IImage> FilterImagesByLanguage(IEnumerable<IImage> images, string imageLanguage, bool addEveryImage, IImage? preferredImage = null)
    {
        var all = images.ToList();
        if (all.Count == 0)
            return all;

        static IImage? FindPreferred(IEnumerable<IImage> source) => source.FirstOrDefault(image => image.IsPreferred);

        IImage? preferred = preferredImage ?? FindPreferred(all);
        if (preferred != null)
        {
            all.RemoveAll(image => image.ID == preferred.ID);
            if (!addEveryImage)
                return [preferred];
        }

        if (string.IsNullOrWhiteSpace(imageLanguage) || imageLanguage.Trim().Equals("SHOKO", StringComparison.OrdinalIgnoreCase))
        {
            var shokoOrdered = all.OrderByDescending(MetadataPriority.IsShokoImage).ThenByDescending(image => image.IsPreferred).ToList();
            return preferred != null ? [preferred, .. shokoOrdered] : (addEveryImage ? shokoOrdered : shokoOrdered.Take(1));
        }

        var languages = imageLanguage.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var ordered = new List<IImage>();
        if (preferred != null)
            ordered.Add(preferred);
        var remaining = new List<IImage>(all);

        foreach (var language in languages)
        {
            if (language.Equals("shoko", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var shokoImage in remaining.Where(MetadataPriority.IsShokoImage).ToList())
                {
                    ordered.Add(shokoImage);
                    remaining.Remove(shokoImage);
                }
            }
            else
            {
                var matches = remaining
                    .Where(image =>
                        (image.LanguageCode ?? "") is var code
                        && (code.Equals(language, StringComparison.OrdinalIgnoreCase) || (language.Equals("none", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(code)))
                    )
                    .ToList();

                foreach (var match in matches)
                {
                    ordered.Add(match);
                    remaining.Remove(match);
                }
            }

            if (!addEveryImage && ordered.Count > 0)
                return ordered.Take(1);
        }

        if (addEveryImage)
            ordered.AddRange(remaining.OrderByDescending(MetadataPriority.IsShokoImage).ThenByDescending(image => image.IsPreferred));
        else if (ordered.Count == 0 && remaining.Count > 0)
            ordered.Add(remaining.First());

        return ordered;
    }

    /// <summary>Build an array of ImageInfo records from the supplied images collection.</summary>
    /// <param name="images">The object providing images.</param>
    /// <param name="title">Alt text for entries.</param>
    /// <param name="addEveryImage">Whether to include all images or only preferred ones.</param>
    /// <param name="imageLanguage">The prioritized language setting string.</param>
    /// <returns>An array of ImageInfo objects.</returns>
    public static ImageInfo[] GenerateImageArray(IWithImages images, string title, bool addEveryImage, string imageLanguage)
    {
        IEnumerable<ImageInfo> Project(ImageEntityType type, string kind) =>
            FilterImagesByLanguage(images.GetAvailableImages(type), imageLanguage, addEveryImage, MetadataPriority.GetPreferredImage(images, type))
                .Select(image => CreateImageInfo(image, title, kind, forceRemote: addEveryImage));

        return [.. Project(ImageEntityType.Backdrop, "background"), .. Project(ImageEntityType.Logo, "clearLogo"), .. Project(ImageEntityType.Primary, "coverPoster")];
    }

    /// <summary>Creates an <see cref="ImageInfo"/> entry for the specified image.</summary>
    /// <param name="image">The Shoko image entity.</param>
    /// <param name="title">Alt text for the image.</param>
    /// <param name="kind">The Plex image type key.</param>
    /// <param name="forceRemote">If true, forces the URL to point to the remote CDN.</param>
    /// <returns>A populated <see cref="ImageInfo"/> instance.</returns>
    internal static ImageInfo CreateImageInfo(IImage image, string title, string kind, bool forceRemote) =>
        new()
        {
            Alt = title,
            Type = kind,
            Url = GetImageUrl(image, forceRemote),
        };

    #endregion
}
