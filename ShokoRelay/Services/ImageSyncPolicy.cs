namespace ShokoRelay.Services;

/// <summary>Ownership and lifecycle rules that keep series artwork separate from mapped season posters.</summary>
public static class ImageSyncPolicy
{
    /// <summary>Classifies a series for local image synchronisation.</summary>
    public enum SeriesImageRole
    {
        /// <summary>A standalone or primary series whose own artwork should be synced.</summary>
        PrimaryOrStandalone,

        /// <summary>A TMDB or manual-override secondary whose Relay series artwork is no longer required.</summary>
        MergeSecondary,

        /// <summary>A mapped Shoko group member whose series artwork remains the season-art fallback.</summary>
        MappedGroupMember,
    }

    /// <summary>Returns the image-sync role for a series.</summary>
    /// <param name="seriesId">The series being processed.</param>
    /// <param name="primaryId">The resolved primary series ID.</param>
    /// <param name="isMappedGroupMember">Whether the series belongs to a mapped Shoko group.</param>
    /// <returns>The ownership role used by series-art sync and cleanup.</returns>
    public static SeriesImageRole ClassifySeries(int seriesId, int primaryId, bool isMappedGroupMember)
    {
        if (seriesId == primaryId)
            return SeriesImageRole.PrimaryOrStandalone;

        return isMappedGroupMember ? SeriesImageRole.MappedGroupMember : SeriesImageRole.MergeSecondary;
    }

    /// <summary>Returns whether Relay series artwork should be uploaded for this role.</summary>
    /// <param name="role">The classified series role.</param>
    /// <returns><c>true</c> when posters, backdrops, and logos should be synced onto the series.</returns>
    public static bool ShouldSyncSeriesArtwork(SeriesImageRole role) => role == SeriesImageRole.PrimaryOrStandalone;

    /// <summary>Returns whether a secondary cleanup pass may purge Relay series artwork.</summary>
    /// <param name="role">The classified series role.</param>
    /// <returns><c>true</c> only for merge secondaries whose series art is no longer required.</returns>
    public static bool ShouldPurgeSecondarySeriesArtwork(SeriesImageRole role) => role == SeriesImageRole.MergeSecondary;

    /// <summary>Returns whether a mapped season poster must be stored on a season entity rather than the member series.</summary>
    /// <returns><c>true</c>; mapped season posters never use the member series Primary image.</returns>
    public static bool MappedSeasonPosterUsesSeasonEntity() => true;

    /// <summary>Selects the Shoko season that should receive a mapped member's Plex season poster.</summary>
    /// <param name="memberSeries">The mapped member series.</param>
    /// <returns>The member's first regular Shoko season, or <c>null</c> when none exists.</returns>
    public static ISeason? ResolveMappedMemberSeason(IShokoSeries? memberSeries)
    {
        if (memberSeries == null)
            return null;

        return memberSeries.Seasons?.Where(static season => season.SeasonNumber > 0 && !season.IsSpecial).OrderBy(static season => season.SeasonNumber).FirstOrDefault()
            ?? memberSeries.PreferredOrdering?.Seasons?.Where(static season => season.SeasonNumber > 0 && !season.IsSpecial).OrderBy(static season => season.SeasonNumber).FirstOrDefault();
    }

    /// <summary>Returns whether a Relay series Primary image is a leftover mapped season poster that must be detached from the member series.</summary>
    /// <param name="isMappedGroupMember">Whether the series is a mapped group member.</param>
    /// <param name="relayOwnedSeriesPrimary">Whether the series Primary image is owned by Relay.</param>
    /// <param name="matchesSeasonPosterHash">Whether the image hash matches a local SeasonNN file.</param>
    /// <param name="matchesSeriesPosterHash">Whether the image hash matches the member's own poster, folder, or show file.</param>
    /// <returns><c>true</c> when the series Primary image is only a misplaced season poster.</returns>
    public static bool ShouldDetachMisplacedSeasonPoster(bool isMappedGroupMember, bool relayOwnedSeriesPrimary, bool matchesSeasonPosterHash, bool matchesSeriesPosterHash) =>
        isMappedGroupMember && relayOwnedSeriesPrimary && matchesSeasonPosterHash && !matchesSeriesPosterHash;

    /// <summary>Returns whether an uploaded local image may become the preferred Shoko image.</summary>
    /// <param name="hasExistingPreferredImage">Whether Shoko already has a preferred image of this type.</param>
    /// <param name="overwritePreferred">Whether the user explicitly allowed Image Sync to replace preferred artwork.</param>
    /// <returns><c>true</c> when the uploaded image should be marked preferred.</returns>
    public static bool ShouldPreferUploadedImage(bool hasExistingPreferredImage, bool overwritePreferred) => overwritePreferred || !hasExistingPreferredImage;

    /// <summary>Returns whether Shoko 6.0.1 can store a non-preferred alternative image.</summary>
    /// <returns><c>true</c>; <c>AddImageCrossReference</c> accepts <c>IsPreferred = false</c>.</returns>
    public static bool CanUploadNonPreferredAlternative() => true;

    /// <summary>Returns whether a Relay-owned image write should be ignored by metadata refresh handling.</summary>
    /// <param name="source">The image cross-reference source.</param>
    /// <param name="relayLocalSource">Relay's local artwork source.</param>
    /// <param name="relayPlexSource">Relay's Plex thumbnail source.</param>
    /// <returns><c>true</c> when the source belongs to Relay.</returns>
    public static bool IsRelayOwnedSource(MetadataSource? source, MetadataSource? relayLocalSource, MetadataSource? relayPlexSource) =>
        source != null && (source == relayLocalSource || source == relayPlexSource);
}
