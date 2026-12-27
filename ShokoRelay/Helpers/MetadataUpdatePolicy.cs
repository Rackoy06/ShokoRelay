namespace ShokoRelay.Helpers;

/// <summary>Classifies Shoko metadata events into targeted Relay update actions.</summary>
public static class MetadataUpdatePolicy
{
    /// <summary>The VFS and Plex work required after a Shoko metadata event.</summary>
    public enum UpdateKind
    {
        /// <summary>No Relay work is required.</summary>
        None,

        /// <summary>Invalidate cache and refresh Plex metadata without touching VFS media links.</summary>
        TitleOnly,

        /// <summary>Update artwork links and refresh Plex metadata without rebuilding episode media links.</summary>
        ImageOnly,

        /// <summary>A structural change that still uses the existing series VFS rebuild path.</summary>
        Structure,
    }

    /// <summary>Default quiet window used to collapse repeated metadata events for the same series.</summary>
    public const int DebounceMilliseconds = 1500;

    /// <summary>Maximum time a continuous metadata event stream may postpone a refresh.</summary>
    public const int MaxDebounceMilliseconds = 10000;

    /// <summary>Classifies a Shoko <see cref="UpdateReason"/> into a Relay update kind.</summary>
    /// <param name="reason">The Shoko update reason.</param>
    /// <returns>The Relay update kind.</returns>
    public static UpdateKind ClassifyReason(UpdateReason reason) =>
        reason switch
        {
            UpdateReason.ImageAdded or UpdateReason.ImageUpdated or UpdateReason.ImageRemoved => UpdateKind.ImageOnly,
            UpdateReason.Added or UpdateReason.Removed => UpdateKind.Structure,
            UpdateReason.Updated => UpdateKind.TitleOnly,
            _ => UpdateKind.None,
        };

    /// <summary>Classifies a text-manager change as a title or overview update.</summary>
    /// <param name="hasTitleOrOverview">Whether the event includes title or overview kinds.</param>
    /// <returns><see cref="UpdateKind.TitleOnly"/> when text changed; otherwise <see cref="UpdateKind.None"/>.</returns>
    public static UpdateKind ClassifyTextChange(bool hasTitleOrOverview) => hasTitleOrOverview ? UpdateKind.TitleOnly : UpdateKind.None;

    /// <summary>Returns whether the update may rebuild episode or movie media links.</summary>
    /// <param name="kind">The classified update kind.</param>
    /// <returns><c>true</c> only for structural changes.</returns>
    public static bool RebuildsMediaLinks(UpdateKind kind) => kind == UpdateKind.Structure;

    /// <summary>Returns whether the update should refresh VFS artwork links.</summary>
    /// <param name="kind">The classified update kind.</param>
    /// <returns><c>true</c> for image-only updates.</returns>
    public static bool RefreshesArtworkLinks(UpdateKind kind) => kind == UpdateKind.ImageOnly;

    /// <summary>Returns whether an image event can be positively identified as a Relay write that is still in progress or inside its grace window.</summary>
    /// <param name="source">The cross-reference source that changed.</param>
    /// <param name="relayLocalSource">Relay's local artwork source.</param>
    /// <param name="relayPlexSource">Relay's Plex thumbnail source.</param>
    /// <param name="imageSyncWriteInProgress">Whether Image Sync is currently writing images.</param>
    /// <param name="matchesRecordedWrite">Whether the event matches a cross-reference Relay just wrote.</param>
    /// <param name="preferredStateMatchesRecordedWrite">Whether the event's preferred state matches the state Relay recorded.</param>
    /// <returns><c>true</c> only when the event is Relay's own in-flight or just-completed write.</returns>
    public static bool ShouldIgnoreRelayImageWrite(
        MetadataSource? source,
        MetadataSource? relayLocalSource,
        MetadataSource? relayPlexSource,
        bool imageSyncWriteInProgress,
        bool matchesRecordedWrite = false,
        bool preferredStateMatchesRecordedWrite = true
    )
    {
        bool relayOwned = source != null && (source == relayLocalSource || source == relayPlexSource);
        if (!relayOwned)
            return false;
        if (imageSyncWriteInProgress)
            return preferredStateMatchesRecordedWrite;
        return matchesRecordedWrite && preferredStateMatchesRecordedWrite;
    }

    /// <summary>Computes the next debounce deadline for a series, collapsing repeated events without postponing forever.</summary>
    /// <param name="nowMs">The current monotonic timestamp.</param>
    /// <param name="existingReadyAtMs">The previously scheduled ready time, if any.</param>
    /// <param name="debounceMs">The quiet window in milliseconds.</param>
    /// <param name="firstQueuedMs">The timestamp of the first event in the current burst.</param>
    /// <param name="maxDebounceMs">The maximum wait from the first event.</param>
    /// <returns>The ready timestamp after coalescing.</returns>
    public static long NextDebounceReadyAt(long nowMs, long? existingReadyAtMs, int debounceMs = DebounceMilliseconds, long? firstQueuedMs = null, int maxDebounceMs = MaxDebounceMilliseconds)
    {
        long candidate = nowMs + debounceMs;
        long capped = firstQueuedMs is { } first ? Math.Min(candidate, first + maxDebounceMs) : candidate;
        return existingReadyAtMs is { } existing ? Math.Min(Math.Max(existing, capped), firstQueuedMs is { } queued ? queued + maxDebounceMs : capped) : capped;
    }

    /// <summary>Merges two update kinds, keeping the stronger VFS action.</summary>
    /// <param name="current">The update already queued for the series.</param>
    /// <param name="incoming">The newly observed update.</param>
    /// <returns>The combined update kind.</returns>
    public static UpdateKind Merge(UpdateKind current, UpdateKind incoming)
    {
        if (current == UpdateKind.Structure || incoming == UpdateKind.Structure)
            return UpdateKind.Structure;
        if (current == UpdateKind.ImageOnly || incoming == UpdateKind.ImageOnly)
            return UpdateKind.ImageOnly;
        if (current == UpdateKind.TitleOnly || incoming == UpdateKind.TitleOnly)
            return UpdateKind.TitleOnly;
        return UpdateKind.None;
    }
}
