using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Image;

namespace ShokoRelay.Helpers;

/// <summary>Resolves titles, overviews, and images so explicit Shoko preferred values always outrank language fallbacks and external providers.</summary>
public static class MetadataPriority
{
    /// <summary>Priority rank used when selecting a metadata value.</summary>
    public enum SourceRank
    {
        /// <summary>An explicit Shoko preferred or custom value.</summary>
        PreferredShoko = 1,

        /// <summary>Other usable Shoko data.</summary>
        OtherShoko = 2,

        /// <summary>TMDB or another external metadata provider.</summary>
        External = 3,

        /// <summary>Local artwork used only when no usable remote image exists.</summary>
        LocalArtwork = 4,
    }

    /// <summary>Returns whether <paramref name="value"/> is a usable metadata string.</summary>
    /// <param name="value">The candidate text.</param>
    /// <returns><c>true</c> when the value contains non-whitespace characters.</returns>
    public static bool HasUsableText(string? value) => !string.IsNullOrWhiteSpace(value);

    /// <summary>Selects the first usable text value in Shoko-first priority order.</summary>
    /// <param name="preferredShoko">Explicit Shoko preferred or custom text.</param>
    /// <param name="otherShoko">Other usable Shoko text, typically a language fallback.</param>
    /// <param name="external">TMDB or another external provider value.</param>
    /// <param name="fallback">Last-resort text when every source is empty.</param>
    /// <returns>The highest-priority usable value, or an empty string.</returns>
    public static string SelectText(string? preferredShoko, string? otherShoko = null, string? external = null, string? fallback = null)
    {
        if (HasUsableText(preferredShoko))
            return preferredShoko!.Trim();
        if (HasUsableText(otherShoko))
            return otherShoko!.Trim();
        if (HasUsableText(external))
            return external!.Trim();
        return HasUsableText(fallback) ? fallback!.Trim() : string.Empty;
    }

    /// <summary>Returns the rank of the first usable text source.</summary>
    /// <param name="preferredShoko">Explicit Shoko preferred or custom text.</param>
    /// <param name="otherShoko">Other usable Shoko text.</param>
    /// <param name="external">External provider text.</param>
    /// <param name="hasLocalArtwork">Whether local artwork exists; unused for text and kept for shared ranking tests.</param>
    /// <returns>The winning source rank, or <c>null</c> when every source is empty.</returns>
    public static SourceRank? RankText(string? preferredShoko, string? otherShoko = null, string? external = null, bool hasLocalArtwork = false)
    {
        if (HasUsableText(preferredShoko))
            return SourceRank.PreferredShoko;
        if (HasUsableText(otherShoko))
            return SourceRank.OtherShoko;
        if (HasUsableText(external))
            return SourceRank.External;
        return hasLocalArtwork ? SourceRank.LocalArtwork : null;
    }

    /// <summary>Returns whether an episode title is an explicit Shoko preferred or custom title that TMDB must not replace.</summary>
    /// <param name="preferredTitle">The episode preferred title value.</param>
    /// <param name="sourceIsUser">Whether the preferred title was set by a user.</param>
    /// <param name="preference">The Shoko text preference attached to the preferred title.</param>
    /// <param name="isDefaultEnumeration">Whether the title is a default value such as <c>Episode 1</c>.</param>
    /// <returns><c>true</c> when the preferred title must be preserved.</returns>
    public static bool IsExplicitPreferredEpisodeTitle(string? preferredTitle, bool sourceIsUser, TextPreference preference, bool isDefaultEnumeration)
    {
        if (!HasUsableText(preferredTitle))
            return false;
        if (sourceIsUser || (preference != default && preference != TextPreference.Language))
            return true;
        return !isDefaultEnumeration;
    }

    /// <summary>Returns whether TMDB grouping or default-title substitution may replace the current episode title.</summary>
    /// <param name="preferredTitle">The episode preferred title value.</param>
    /// <param name="sourceIsUser">Whether the preferred title was set by a user.</param>
    /// <param name="preference">The Shoko text preference attached to the preferred title.</param>
    /// <param name="isDefaultEnumeration">Whether the current title is a default enumeration.</param>
    /// <returns><c>true</c> only when no explicit preferred Shoko episode title exists.</returns>
    public static bool CanExternalTitleReplaceEpisodeTitle(string? preferredTitle, bool sourceIsUser, TextPreference preference, bool isDefaultEnumeration) =>
        !IsExplicitPreferredEpisodeTitle(preferredTitle, sourceIsUser, preference, isDefaultEnumeration);

    /// <summary>Selects the winning image source rank.</summary>
    /// <param name="hasPreferredShokoImage">Whether Shoko has an explicit preferred image of this type.</param>
    /// <param name="hasOtherShokoImage">Whether Shoko has another usable image of this type.</param>
    /// <param name="hasExternalImage">Whether TMDB or another provider has a usable image of this type.</param>
    /// <param name="hasLocalArtwork">Whether a local artwork file of this type exists.</param>
    /// <returns>The winning source rank, or <c>null</c> when no image exists.</returns>
    public static SourceRank? RankImage(bool hasPreferredShokoImage, bool hasOtherShokoImage, bool hasExternalImage, bool hasLocalArtwork)
    {
        if (hasPreferredShokoImage)
            return SourceRank.PreferredShoko;
        if (hasOtherShokoImage)
            return SourceRank.OtherShoko;
        if (hasExternalImage)
            return SourceRank.External;
        return hasLocalArtwork ? SourceRank.LocalArtwork : null;
    }

    /// <summary>Returns whether local artwork may be exposed for Plex when remote images are evaluated first.</summary>
    /// <param name="hasPreferredShokoImage">Whether Shoko has an explicit preferred image of this type.</param>
    /// <param name="hasOtherShokoImage">Whether Shoko has another usable image of this type.</param>
    /// <param name="hasExternalImage">Whether TMDB or another provider has a usable image of this type.</param>
    /// <returns><c>true</c> only when no usable Shoko or external image exists.</returns>
    public static bool ShouldExposeLocalArtwork(bool hasPreferredShokoImage, bool hasOtherShokoImage, bool hasExternalImage) =>
        RankImage(hasPreferredShokoImage, hasOtherShokoImage, hasExternalImage, hasLocalArtwork: true) == SourceRank.LocalArtwork;

    /// <summary>Gets Shoko's preferred image for <paramref name="type"/>, including inherited preferred images from linked entries.</summary>
    /// <param name="entity">The metadata entity.</param>
    /// <param name="type">The image type to resolve.</param>
    /// <returns>The preferred image, or <c>null</c> when none is set.</returns>
    public static IImage? GetPreferredImage(IWithImages? entity, ImageEntityType type)
    {
        if (entity == null)
            return null;

        try
        {
            if (entity.GetPreferredImageForType(type) is { IsAvailable: true, IsEnabled: true } preferred)
                return preferred;
        }
        catch
        {
            // Tests and incomplete hosts may not have Shoko's static image services available.
        }

        return entity.GetPreferredOwnImage(type);
    }

    /// <summary>Gets the best usable Shoko image of <paramref name="type"/> after the preferred image.</summary>
    /// <param name="entity">The metadata entity.</param>
    /// <param name="type">The image type to resolve.</param>
    /// <returns>A usable Shoko image, or <c>null</c>.</returns>
    public static IImage? GetOtherShokoImage(IWithImages? entity, ImageEntityType type)
    {
        if (entity == null)
            return null;

        try
        {
            if (entity.GetBestImageForType(type) is { } best && IsShokoImage(best))
                return best;
        }
        catch
        {
            // Fall through to the available-image scan when Shoko services are unavailable.
        }

        return entity.GetAvailableImages(type).FirstOrDefault(IsShokoImage);
    }

    /// <summary>Gets a usable TMDB or other external image of <paramref name="type"/>.</summary>
    /// <param name="entity">The metadata entity.</param>
    /// <param name="type">The image type to resolve.</param>
    /// <param name="languageSetting">Language tokens used only after preferred and other Shoko images are absent.</param>
    /// <returns>A usable external image, or <c>null</c>.</returns>
    public static IImage? GetExternalImage(IWithImages? entity, ImageEntityType type, string? languageSetting)
    {
        if (entity == null)
            return null;

        var external = entity.GetAvailableImages(type).Where(static image => !IsShokoImage(image)).ToList();
        if (external.Count == 0)
            return null;

        return ImageHelper.FilterImagesByLanguage(external, languageSetting ?? "SHOKO", addEveryImage: false).FirstOrDefault() ?? external[0];
    }

    /// <summary>Resolves the image Relay should publish for an entity, using preferred Shoko images before language or TMDB fallbacks.</summary>
    /// <param name="entity">The metadata entity.</param>
    /// <param name="type">The image type to resolve.</param>
    /// <param name="languageSetting">Language tokens used only for fallback selection.</param>
    /// <returns>The winning image, or <c>null</c> when the entity has no usable image.</returns>
    public static IImage? ResolveImage(IWithImages? entity, ImageEntityType type, string? languageSetting)
    {
        if (GetPreferredImage(entity, type) is { } preferred)
            return preferred;
        if (GetOtherShokoImage(entity, type) is { } shoko)
            return shoko;
        return GetExternalImage(entity, type, languageSetting);
    }

    /// <summary>Returns whether the entity has any usable Shoko image of <paramref name="type"/>.</summary>
    /// <param name="entity">The metadata entity.</param>
    /// <param name="type">The image type to inspect.</param>
    /// <returns><c>true</c> when a preferred or other Shoko image is available.</returns>
    public static bool HasUsableShokoImage(IWithImages? entity, ImageEntityType type) => GetPreferredImage(entity, type) != null || GetOtherShokoImage(entity, type) != null;

    /// <summary>Returns whether the entity has any usable image of <paramref name="type"/> from Shoko or an external provider.</summary>
    /// <param name="entity">The metadata entity.</param>
    /// <param name="type">The image type to inspect.</param>
    /// <returns><c>true</c> when a remote image can be published.</returns>
    public static bool HasUsableRemoteImage(IWithImages? entity, ImageEntityType type) => HasUsableShokoImage(entity, type) || entity?.GetAvailableImages(type).Any() == true;

    /// <summary>Resolves the episode image Plex should receive, publishing Shoko artwork even when TMDB thumbnails are disabled.</summary>
    /// <param name="episode">The episode metadata.</param>
    /// <param name="fallbackEntity">Optional TMDB episode or movie used only when TMDB thumbnails are enabled and Shoko has no usable episode image.</param>
    /// <param name="tmdbThumbnailsEnabled">Whether the optional TMDB thumbnail feature is enabled.</param>
    /// <param name="languageSetting">Language tokens used only for TMDB fallback selection.</param>
    /// <returns>The image Relay should publish, or <c>null</c> when Plex should keep its generated thumbnail or local fallback.</returns>
    public static IImage? ResolvePublishedEpisodeImage(IWithImages? episode, IWithImages? fallbackEntity, bool tmdbThumbnailsEnabled, string? languageSetting)
    {
        if (GetPreferredImage(episode, ImageEntityType.Backdrop) is { } preferred)
            return preferred;
        if (GetOtherShokoImage(episode, ImageEntityType.Backdrop) is { } shoko)
            return shoko;
        if (!tmdbThumbnailsEnabled)
            return null;
        return ResolveImage(episode, ImageEntityType.Backdrop, languageSetting) ?? ResolveImage(fallbackEntity, ImageEntityType.Backdrop, languageSetting);
    }

    /// <summary>Returns whether Plex can receive a usable remote episode thumbnail, so local episode artwork may be hidden.</summary>
    /// <param name="episode">The episode metadata.</param>
    /// <param name="fallbackEntity">Optional TMDB episode or movie fallback.</param>
    /// <param name="tmdbThumbnailsEnabled">Whether the optional TMDB thumbnail feature is enabled.</param>
    /// <param name="languageSetting">Language tokens used only for TMDB fallback selection.</param>
    /// <returns><c>true</c> when a remote episode image will be published to Plex.</returns>
    public static bool CanPublishEpisodeThumb(IWithImages? episode, IWithImages? fallbackEntity, bool tmdbThumbnailsEnabled, string? languageSetting) =>
        ResolvePublishedEpisodeImage(episode, fallbackEntity, tmdbThumbnailsEnabled, languageSetting) != null;

    /// <summary>Resolves a mapped group's image without letting a lower-priority TMDB group image replace a usable Shoko group image.</summary>
    /// <param name="group">The mapped Shoko group.</param>
    /// <param name="type">The image type to resolve.</param>
    /// <returns>The preferred or other usable Shoko group image, or <c>null</c>.</returns>
    public static IImage? ResolveGroupShokoImage(IWithImages? group, ImageEntityType type) => GetPreferredImage(group, type) ?? GetOtherShokoImage(group, type);

    /// <summary>Returns whether <paramref name="image"/> originated from Shoko or a Shoko-managed local source rather than TMDB.</summary>
    /// <param name="image">The image to classify.</param>
    /// <returns><c>true</c> when the image is treated as Shoko data.</returns>
    public static bool IsShokoImage(IImage image) =>
        image.Source == MetadataSource.Shoko
        || image.Source == MetadataSource.AniDB
        || image.Source == MetadataSource.User
        || image.Source.IsLocal
        || image.CrossReference?.Source == MetadataSource.Shoko
        || image.CrossReference?.Source == MetadataSource.User;
}
