using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.Metadata.Containers;

namespace ShokoRelay.Vfs;

public partial class VfsBuilder
{
    /// <summary>Updates Plex-detectable artwork links for one series without rebuilding episode or movie media links.</summary>
    /// <param name="seriesId">The Shoko series ID whose artwork links should be refreshed.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The number of artwork links created or removed.</returns>
    public int RefreshSeriesArtworkLinks(int seriesId, CancellationToken cancellationToken = default)
    {
        if (Settings.Advanced.DisableVfsGeneration)
            return 0;

        var series = metadataService.GetShokoSeriesByID(seriesId);
        if (series == null)
            return 0;

        int primaryId = series.GetPrimaryId(metadataService);
        var primarySeries = metadataService.GetShokoSeriesByID(primaryId) ?? series;
        var fileData = MapHelper.GetConsolidatedSeriesFileData(primarySeries, metadataService);
        var vfsPaths = VfsShared.ResolveSeriesVfsPaths(primarySeries, metadataService).Where(fileSystem.DirectoryExists).ToList();
        if (vfsPaths.Count == 0)
            return 0;

        var session = new VfsBuildSession(videoService);
        var videoBaseNames = new HashSet<string>(
            fileData.Mappings.Select(mapping => Path.GetFileNameWithoutExtension(mapping.FileName)).Where(name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase
        );
        var state = new SeriesBuildState(
            primarySeries,
            VfsShared.ResolveRootFolderName(),
            VfsShared.ResolveMovieRootFolderName(),
            primarySeries.GetDisplayTitle() ?? primaryId.ToString(),
            primaryId,
            skipCheck: false,
            [],
            session,
            fileData,
            videoBaseNames,
            [],
            2,
            [],
            null
        );

        var physicalArtwork = new HashSet<string>(VfsShared.PathComparer);
        var refreshedFolders = new HashSet<string>(VfsShared.PathComparer);
        var (doStandard, doMovie) = MapHelper.GetGenerationModes(MapHelper.IsMovie(primarySeries), Settings.Advanced.MovieGenerationMode);

        foreach (var mapping in fileData.Mappings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryResolveAndValidate(state, mapping, out var sourceInfo))
                continue;

            string episodeId = mapping.PrimaryEpisode.ID.ID;
            bool preferMovieFolder = doMovie && !doStandard;
            string? seriesPath = VfsArtworkFolders.ResolveMappingFolder(vfsPaths, primaryId, episodeId, state.RootFolderName, state.MovieRootName, preferMovieFolder);
            if (string.IsNullOrWhiteSpace(seriesPath))
                continue;

            refreshedFolders.Add(seriesPath);
            string sourceDir = Path.GetDirectoryName(sourceInfo.SourcePath)!;
            CollectPhysicalArtwork(sourceDir, physicalArtwork, videoBaseNames);
            if (state.LinkedSeriesMetaDirs.Add($"{sourceDir}\0{seriesPath}"))
                state.PendingSeriesMetaDirs.Add((sourceDir, seriesPath, sourceInfo.ImportRoot, "", true));
            if (VfsHelper.TryGetSeasonParentDirectory(sourceDir, sourceInfo.ImportRoot, out string parentDir) && state.LinkedSeriesMetaDirs.Add($"{parentDir}\0{seriesPath}"))
            {
                CollectPhysicalArtwork(parentDir, physicalArtwork, videoBaseNames);
                state.PendingSeriesMetaDirs.Add((parentDir, seriesPath, sourceInfo.ImportRoot, "", true));
            }

            if (mapping.PrimaryEpisode is IShokoEpisode mappedEpisode && GroupMappingHelper.TryGetSeasonNumber(mappedEpisode.Series, metadataService) is int mappedSeason)
                LinkGroupSeasonPoster(state, sourceDir, seriesPath, mappedSeason, sourceInfo.ImportRoot, mappedEpisode.Series);

            string seasonPath = doMovie && !doStandard ? seriesPath : Path.Combine(seriesPath, VfsHelper.SanitizeName(PlexMapping.GetSeasonFolder(mapping.Coords.Season)));
            if (!fileSystem.DirectoryExists(seasonPath))
                continue;

            string fileIdToken = $"[{mapping.Video.LocalID}]";
            string? vfsVideo = fileSystem.GetFilePaths(seasonPath).FirstOrDefault(file => Path.GetFileName(file).Contains(fileIdToken, StringComparison.OrdinalIgnoreCase));
            if (vfsVideo == null)
                continue;

            var shokoEpisode = mapping.PrimaryEpisode as IShokoEpisode;
            var tmdbEpisode = shokoEpisode?.GetLinkedEpisodes(MetadataSource.TMDB)?.FirstOrDefault();
            var tmdbMovie = shokoEpisode?.GetLinkedMovies(MetadataSource.TMDB)?.FirstOrDefault();
            bool suppressEpisodeArtwork = MetadataPriority.CanPublishEpisodeThumb(mapping.PrimaryEpisode, (IWithImages?)tmdbEpisode ?? tmdbMovie, Settings.TmdbThumbnails, Settings.TmdbImageLanguage);
            string destinationBase = Path.GetFileNameWithoutExtension(vfsVideo);
            assetLinker.LinkEpisodeArtwork(
                sourceInfo.SourcePath,
                sourceDir,
                destinationBase,
                seasonPath,
                state.Session.SubtitleFileCache,
                ref state.Planned,
                ref state.Created,
                (name, source) =>
                {
                    string destinationPath = Path.Combine(seasonPath, name);
                    state.ExpectedFiles.Add(destinationPath);
                    if (!string.IsNullOrWhiteSpace(source))
                        VfsArtworkOwnership.Record(seriesPath, destinationPath, source, fileSystem);
                },
                suppressEpisodeArtwork
            );
            videoBaseNames.Add(destinationBase);
        }

        FlushSeriesArtworkLinks(state);
        int changed = state.Created;
        foreach (string vfsPath in refreshedFolders)
            changed += VfsArtworkOwnership.RemoveStaleGeneratedArtwork(vfsPath, fileSystem, state.ExpectedFiles, physicalArtwork, state.VideoBaseNames, logger);
        return changed;
    }

    /// <summary>Records physical artwork files discovered beside media so VFS cleanup never treats them as disposable.</summary>
    /// <param name="sourceDir">The physical media directory.</param>
    /// <param name="physicalArtwork">The set of physical artwork paths.</param>
    /// <param name="episodeBaseNames">Optional episode video base names used to detect episode artwork.</param>
    private void CollectPhysicalArtwork(string sourceDir, HashSet<string> physicalArtwork, IReadOnlySet<string>? episodeBaseNames = null)
    {
        if (string.IsNullOrWhiteSpace(sourceDir) || !fileSystem.DirectoryExists(sourceDir))
            return;

        foreach (string file in fileSystem.GetFilePaths(sourceDir))
            if (LocalArtworkPolicy.Classify(Path.GetFileName(file), episodeBaseNames) != LocalArtworkPolicy.ArtworkKind.NotArtwork)
                physicalArtwork.Add(file);
    }
}
