using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image.CrossReferences;

namespace ShokoRelay.Vfs;

public partial class VfsWatcher
{
    /// <summary>Subscribes to Shoko metadata, image, and text events that can change Plex titles or artwork.</summary>
    private void SubscribeMetadataEvents()
    {
        metadataService.SeriesUpdated += OnSeriesMetadataUpdated;
        metadataService.SeasonUpdated += OnSeasonMetadataUpdated;
        metadataService.EpisodeUpdated += OnEpisodeMetadataUpdated;
        imageManager.ImageCrossReferenceAdded += OnImageCrossReferenceChanged;
        imageManager.ImageCrossReferenceUpdated += OnImageCrossReferenceChanged;
        imageManager.ImageCrossReferenceRemoved += OnImageCrossReferenceChanged;
        textManager.EntityTextsChanged += OnEntityTextsChanged;
        textManager.TextUpdated += OnTextUpdated;
    }

    /// <summary>Unsubscribes from Shoko metadata, image, and text events.</summary>
    private void UnsubscribeMetadataEvents()
    {
        metadataService.SeriesUpdated -= OnSeriesMetadataUpdated;
        metadataService.SeasonUpdated -= OnSeasonMetadataUpdated;
        metadataService.EpisodeUpdated -= OnEpisodeMetadataUpdated;
        imageManager.ImageCrossReferenceAdded -= OnImageCrossReferenceChanged;
        imageManager.ImageCrossReferenceUpdated -= OnImageCrossReferenceChanged;
        imageManager.ImageCrossReferenceRemoved -= OnImageCrossReferenceChanged;
        textManager.EntityTextsChanged -= OnEntityTextsChanged;
        textManager.TextUpdated -= OnTextUpdated;
    }

    /// <summary>Handles Shoko series metadata updates without rebuilding the media library.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="event">Event parameters containing the updated series.</param>
    private void OnSeriesMetadataUpdated(object? sender, SeriesInfoUpdatedEventArgs @event) => RunEventHandler(nameof(OnSeriesMetadataUpdated), () =>
        {
            var seriesIds = @event.SeriesInfo is IShokoSeries series
                ? ResolveAffectedPrimaryIds(series.LocalID)
                : @event.SeriesInfo?.ShokoSeries?.SelectMany(linked => ResolveAffectedPrimaryIds(linked.LocalID)) ?? [];
            EnqueueMetadataUpdate(seriesIds, MetadataUpdatePolicy.ClassifyReason(@event.Reason));
        });

    /// <summary>Handles Shoko season metadata updates for the owning series.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="event">Event parameters containing the updated season.</param>
    private void OnSeasonMetadataUpdated(object? sender, SeasonInfoUpdatedEventArgs @event) => RunEventHandler(nameof(OnSeasonMetadataUpdated), () =>
        {
            var seriesIds = @event.SeriesInfo is IShokoSeries series
                ? ResolveAffectedPrimaryIds(series.LocalID)
                : @event.SeriesInfo?.ShokoSeries?.SelectMany(linked => ResolveAffectedPrimaryIds(linked.LocalID)) ?? [];
            EnqueueMetadataUpdate(seriesIds, MetadataUpdatePolicy.ClassifyReason(@event.Reason));
        });

    /// <summary>Handles Shoko episode metadata updates for the owning series.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="event">Event parameters containing the updated episode.</param>
    private void OnEpisodeMetadataUpdated(object? sender, EpisodeInfoUpdatedEventArgs @event) => RunEventHandler(nameof(OnEpisodeMetadataUpdated), () =>
        {
            var seriesIds = @event.SeriesInfo is IShokoSeries series
                ? ResolveAffectedPrimaryIds(series.LocalID)
                : @event.SeriesInfo?.ShokoSeries?.SelectMany(linked => ResolveAffectedPrimaryIds(linked.LocalID)) ?? [];
            EnqueueMetadataUpdate(seriesIds, MetadataUpdatePolicy.ClassifyReason(@event.Reason));
        });

    /// <summary>Handles preferred or available image cross-reference changes.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="event">Event parameters containing the changed cross-reference.</param>
    private void OnImageCrossReferenceChanged(object? sender, ImageCrossReferenceEventArgs @event) => RunEventHandler(nameof(OnImageCrossReferenceChanged), () =>
        {
            var xref = @event.ImageCrossReference;
            if (xref == null)
                return;
            if (imageSyncService.ShouldSuppressImageEvent(xref))
                return;

            EnqueueMetadataUpdate(ResolveSeriesIdsFromImageCrossReference(xref), MetadataUpdatePolicy.UpdateKind.ImageOnly);
        });

    /// <summary>Handles preferred or custom title and overview changes.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="event">Event parameters containing the changed entity and text kinds.</param>
    private void OnEntityTextsChanged(object? sender, EntityTextsChangedEventArgs @event) => RunEventHandler(nameof(OnEntityTextsChanged), () =>
        {
            bool relevant = @event.Kinds.Contains(TextKind.Title) || @event.Kinds.Contains(TextKind.Overview);
            var kind = MetadataUpdatePolicy.ClassifyTextChange(relevant);
            if (kind == MetadataUpdatePolicy.UpdateKind.None)
                return;
            EnqueueMetadataUpdate(ResolveSeriesIdsFromEntity(@event.EntityID), kind);
        });

    /// <summary>Handles individual text updates that may change a preferred title or overview.</summary>
    /// <param name="sender">Event sender.</param>
    /// <param name="event">Event parameters containing the updated text.</param>
    private void OnTextUpdated(object? sender, TextEventArgs @event) => RunEventHandler(nameof(OnTextUpdated), () =>
        {
            if (@event.Text?.EntityID is not { } entityId)
                return;
            EnqueueMetadataUpdate(ResolveSeriesIdsFromEntity(entityId), MetadataUpdatePolicy.UpdateKind.TitleOnly);
        });

    /// <summary>Queues a targeted metadata update for the affected primary series IDs.</summary>
    /// <param name="seriesIds">The affected series IDs.</param>
    /// <param name="kind">The update kind.</param>
    private void EnqueueMetadataUpdate(IEnumerable<int> seriesIds, MetadataUpdatePolicy.UpdateKind kind)
    {
        if (kind is MetadataUpdatePolicy.UpdateKind.None or MetadataUpdatePolicy.UpdateKind.Structure)
        {
            if (kind == MetadataUpdatePolicy.UpdateKind.Structure)
                EnqueueSeries(seriesIds, invalidateMetadata: true);
            return;
        }

        bool anyQueued = false;
        long now = Environment.TickCount64;
        foreach (int seriesId in seriesIds.Distinct())
        {
            if (seriesId <= 0)
                continue;

            plexMetadata.InvalidateCache(seriesId);
            _pendingMetadata.AddOrUpdate(
                seriesId,
                _ => (now, MetadataUpdatePolicy.NextDebounceReadyAt(now, null, firstQueuedMs: now), kind),
                (_, existing) =>
                    (existing.FirstQueuedMs, MetadataUpdatePolicy.NextDebounceReadyAt(now, existing.ReadyAtMs, firstQueuedMs: existing.FirstQueuedMs), MetadataUpdatePolicy.Merge(existing.Kind, kind))
            );
            anyQueued = true;
        }

        if (anyQueued)
            KickMetadataLoop();
    }

    /// <summary>Starts the targeted metadata processing loop if it is not already running.</summary>
    private void KickMetadataLoop()
    {
        lock (_gate)
        {
            if (_metadataProcessing || _stopCts is not { IsCancellationRequested: false } stopCts)
                return;
            _metadataProcessing = true;
            var stopToken = stopCts.Token;
            VfsShared.RunDetached(() => ProcessMetadataQueueAsync(stopToken));
        }
    }

    /// <summary>Processes debounced title and artwork updates without rebuilding episode media links.</summary>
    /// <param name="stopToken">Cancellation token signaled when the watcher stops.</param>
    /// <returns>A task representing the metadata queue operation.</returns>
    private async Task ProcessMetadataQueueAsync(CancellationToken stopToken)
    {
        while (!stopToken.IsCancellationRequested)
        {
            var ready = new List<(int SeriesId, MetadataUpdatePolicy.UpdateKind Kind)>();
            long now = Environment.TickCount64;
            long earliestReadyAt = long.MaxValue;

            foreach (var (seriesId, entry) in _pendingMetadata)
            {
                if (now >= entry.ReadyAtMs)
                {
                    if (_pendingMetadata.TryRemove(new KeyValuePair<int, (long FirstQueuedMs, long ReadyAtMs, MetadataUpdatePolicy.UpdateKind Kind)>(seriesId, entry)))
                        ready.Add((seriesId, entry.Kind));
                }
                else if (entry.ReadyAtMs < earliestReadyAt)
                    earliestReadyAt = entry.ReadyAtMs;
            }

            if (ready.Count == 0)
            {
                if (_pendingMetadata.IsEmpty)
                {
                    lock (_gate)
                        if (_pendingMetadata.IsEmpty || stopToken.IsCancellationRequested)
                        {
                            _metadataProcessing = false;
                            return;
                        }
                    continue;
                }

                int delayMs = (int)Math.Clamp(earliestReadyAt - now, 50, 500);
                try
                {
                    await Task.Delay(delayMs, stopToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
                {
                    break;
                }
                continue;
            }

            foreach (var (seriesId, kind) in ready)
            {
                try
                {
                    await ApplyTargetedMetadataUpdateAsync(seriesId, kind, stopToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "VFS: Targeted metadata update failed for series [{SeriesId}]", seriesId);
                }
            }
        }

        lock (_gate)
            _metadataProcessing = false;
    }

    /// <summary>Applies a title-only or image-only update for one series.</summary>
    /// <param name="seriesId">The primary series ID.</param>
    /// <param name="kind">The update kind.</param>
    /// <param name="token">Cancellation token.</param>
    /// <returns>A task representing the targeted update.</returns>
    private async Task ApplyTargetedMetadataUpdateAsync(int seriesId, MetadataUpdatePolicy.UpdateKind kind, CancellationToken token)
    {
        plexMetadata.InvalidateCache(seriesId);
        if (MetadataUpdatePolicy.RebuildsMediaLinks(kind))
            return;

        if (MetadataUpdatePolicy.RefreshesArtworkLinks(kind))
        {
            await VfsShared.VfsLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                builder.RefreshSeriesArtworkLinks(seriesId, token);
            }
            finally
            {
                VfsShared.VfsLock.Release();
            }
        }

        if (!plexClient.IsEnabled || metadataService.GetShokoSeriesByID(seriesId) is not { } series)
            return;

        if (MetadataUpdatePolicy.RefreshesArtworkLinks(kind) && Settings.Automation.ScanOnVfsRefresh)
            foreach (var path in VfsShared.ResolveSeriesVfsPaths(series, metadataService))
                if (fileSystem.DirectoryExists(path))
                    await plexClient.RefreshSectionPathAsync(path, token).ConfigureAwait(false);

        var vfsPaths = VfsShared.ResolveSeriesVfsPaths(series, metadataService).ToList();
        var matchingTargetIds = vfsPaths.SelectMany(plexClient.GetMatchingTargetsForPath).Select(match => (match.Target.ServerId, match.Target.SectionId)).ToHashSet();
        foreach (var target in plexClient.GetConfiguredTargets())
        {
            if (matchingTargetIds.Count > 0 && !matchingTargetIds.Contains((target.ServerId, target.SectionId)))
                continue;

            var ratingKeys = await plexClient.FindRatingKeysForShokoSeriesInSectionAsync(series.LocalID, target, metadataService, token).ConfigureAwait(false);
            foreach (int ratingKey in ratingKeys)
                await plexClient.RefreshMetadataAsync(ratingKey, target, token).ConfigureAwait(false);
        }
    }

    /// <summary>Resolves the primary series IDs that should refresh when a series changes.</summary>
    /// <param name="seriesId">The changed series ID.</param>
    /// <returns>The primary series IDs to refresh.</returns>
    private IEnumerable<int> ResolveAffectedPrimaryIds(int seriesId)
    {
        int primaryId = OverrideHelper.GetPrimary(seriesId, metadataService);
        yield return primaryId;
        if (seriesId != primaryId)
            yield return seriesId;
    }

    /// <summary>Maps an image cross-reference to the Shoko series IDs whose Plex metadata should refresh.</summary>
    /// <param name="xref">The changed image cross-reference.</param>
    /// <returns>The affected series IDs.</returns>
    private IEnumerable<int> ResolveSeriesIdsFromImageCrossReference(IImageCrossReference xref)
    {
        try
        {
            if (xref.GetEntity() is { } entity)
                return ResolveSeriesIdsFromEntity(entity);
        }
        catch
        {
            // Fall through to the stored entity identifier when the live entity cannot be resolved.
        }

        return ResolveSeriesIdsFromEntity(xref.EntityID);
    }

    /// <summary>Maps a metadata entity identifier to the affected Shoko series IDs.</summary>
    /// <param name="entityId">The changed entity identifier.</param>
    /// <returns>The affected series IDs.</returns>
    private IEnumerable<int> ResolveSeriesIdsFromEntity(MetadataGuid entityId)
    {
        if (entityId.EntityType == MetadataEntityType.Series && entityId.TryGetNumericID(out int seriesId))
            return ResolveAffectedPrimaryIds(seriesId);

        if (entityId.EntityType == MetadataEntityType.Season && metadataService.GetSeason(entityId) is { } season)
            return ResolveSeriesIdsFromSeason(season);

        if (entityId.EntityType == MetadataEntityType.Episode && metadataService.GetEpisode(entityId) is { } episode)
            return ResolveSeriesIdsFromEpisode(episode);

        if (
            (entityId.EntityType == MetadataEntityType.Collection || entityId.Source == MetadataSource.Shoko)
            && entityId.TryGetNumericID(out int groupId)
            && metadataService.GetShokoGroupByID(groupId) is { } group
        )
            return (group.AllSeries ?? []).SelectMany(series => ResolveAffectedPrimaryIds(series.LocalID)).Distinct();

        return [];
    }

    /// <summary>Maps a live metadata entity to the affected Shoko series IDs.</summary>
    /// <param name="entity">The changed entity.</param>
    /// <returns>The affected series IDs.</returns>
    private IEnumerable<int> ResolveSeriesIdsFromEntity(IWithImages entity) =>
        entity switch
        {
            IShokoSeries series => ResolveAffectedPrimaryIds(series.LocalID),
            IShokoGroup group => (group.AllSeries ?? []).SelectMany(series => ResolveAffectedPrimaryIds(series.LocalID)).Distinct(),
            ISeason season => ResolveSeriesIdsFromSeason(season),
            IEpisode episode => ResolveSeriesIdsFromEpisode(episode),
            ISeries series when series.ShokoSeries.FirstOrDefault() is { } shokoSeries => ResolveAffectedPrimaryIds(shokoSeries.LocalID),
            _ => [],
        };

    /// <summary>Maps a season to its owning Shoko series IDs.</summary>
    /// <param name="season">The changed season.</param>
    /// <returns>The affected series IDs.</returns>
    private IEnumerable<int> ResolveSeriesIdsFromSeason(ISeason season) =>
        season.Series?.ShokoSeries?.SelectMany(series => ResolveAffectedPrimaryIds(series.LocalID)).Distinct()
        ?? (season.Series is IShokoSeries shokoSeries ? ResolveAffectedPrimaryIds(shokoSeries.LocalID) : []);

    /// <summary>Maps an episode to its owning Shoko series IDs.</summary>
    /// <param name="episode">The changed episode.</param>
    /// <returns>The affected series IDs.</returns>
    private IEnumerable<int> ResolveSeriesIdsFromEpisode(IEpisode episode) =>
        episode is IShokoEpisode shokoEpisode ? ResolveAffectedPrimaryIds(shokoEpisode.ShokoSeriesID) : episode.ShokoEpisodes.SelectMany(linked => ResolveAffectedPrimaryIds(linked.ShokoSeriesID)).Distinct();
}
