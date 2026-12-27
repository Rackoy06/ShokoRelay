using System.Diagnostics;
using Shoko.Abstractions.FileSystem;

namespace ShokoRelay.Vfs;

public partial class VfsBuilder
{
    #region Audit

    /// <summary>Audits the VFS to find and remove orphaned series folders and broken symlinks.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="progress">Optional progress reporter (0 to 100).</param>
    /// <returns>A result object containing audit statistics.</returns>
    public VfsAuditResult Audit(CancellationToken cancellationToken = default, IProgress<decimal>? progress = null)
    {
        if (Settings.Advanced.DisableVfsGeneration)
        {
            logger.LogInformation("VFS Audit: Skipped -> VFS generation is disabled.");
            return new VfsAuditResult(0, 0, 0, [], []);
        }

        GroupMappingHelper.Warm(metadataService);
        logger.LogInformation("VFS Audit: Starting task...");
        var stopwatch = Stopwatch.StartNew();

        var removed = new ConcurrentBag<string>();
        var errors = new ConcurrentBag<string>();
        var (brokenLinks, orphanedFolders, seriesChecked, blueprintUpdated) = (0, 0, 0, 0);
        var (tvSeriesChecked, movieSeriesChecked, tvBrokenLinksRemoved, movieBrokenLinksRemoved, orphanedSeriesFoldersRemoved, emptySubfoldersRemoved) = (0, 0, 0, 0, 0, 0);

        string rootName = VfsShared.ResolveRootFolderName();
        string movieRootName = VfsShared.ResolveMovieRootFolderName();
        var allRoots = VfsShared.GetVfsBasePaths(videoService, onlyVfsEnabled: true);

        var validFolderIds = new HashSet<int>();
        var validMovieFolders = new HashSet<int>();
        var allSeries = metadataService.GetAllShokoSeries();
        var mode = Settings.Advanced.MovieGenerationMode;

        if (allSeries != null)
            foreach (var series in allSeries)
            {
                int folderId = series.GetPrimaryId(metadataService);
                var (doStandard, doMovie) = MapHelper.GetGenerationModes(MapHelper.IsMovie(series), mode);

                if (doStandard)
                    validFolderIds.Add(folderId);

                if (doMovie)
                    foreach (var episode in series.Episodes.Where(episode => episode.Type == EpisodeType.Episode))
                        validMovieFolders.Add(episode.LocalID);
            }

        var blueprint = VfsShared.LoadBlueprint();
        var recursiveOptions = new FileSystemListingOptions { Recursive = true };
        var stagedProgress = progress.InStages(1m, 1m);
        stagedProgress.Report(0);

        void AuditRoot(string rootFolderName, HashSet<int> validIds, bool isMovieRoot)
        {
            var rootFolders = allRoots
                .Select(root => Path.Combine(root, rootFolderName))
                .Where(fileSystem.DirectoryExists)
                .SelectMany(vfsRoot => fileSystem.GetDirectoryPaths(vfsRoot, cancellationToken: cancellationToken))
                .ToList();
            var rootProgress = stagedProgress.Throttle().ForItems(rootFolders.Count);
            if (rootFolders.Count == 0)
            {
                rootProgress.Report(0);
                return;
            }

            Parallel.ForEach(rootFolders, DefaultParallelOptions(cancellationToken), seriesFolder =>
            {
                try
                {
                    string folderName = Path.GetFileName(seriesFolder);

                    // Ignore special files/folders like .ignore
                    if (folderName.StartsWith('.'))
                        return;

                    if (!int.TryParse(folderName, out int parsedFolderId) || !validIds.Contains(parsedFolderId))
                    {
                        try
                        {
                            VfsArtworkOwnership.RemoveOwnedEntries(seriesFolder, fileSystem, logger);
                            if (VfsSafeDelete.EnumerateEntriesWithoutFollowing(seriesFolder).Any())
                            {
                                errors.Add($"Preserved unowned content in orphaned folder {seriesFolder}");
                                logger.LogWarning("VFS Audit: Preserving orphaned folder '{Path}' because it still contains unowned or ambiguous content", seriesFolder);
                                return;
                            }

                            if (VfsSafeDelete.IsReparsePoint(seriesFolder))
                                VfsSafeDelete.DeleteDirectoryTree(seriesFolder);
                            else if (!VfsArtworkOwnership.TryDeleteOwnedEmptyDirectory(seriesFolder, fileSystem, logger))
                            {
                                errors.Add($"Preserved unowned empty folder {seriesFolder}");
                                logger.LogWarning("VFS Audit: Preserving empty folder '{Path}' because Relay ownership could not be established", seriesFolder);
                                return;
                            }

                            if (fileSystem.DirectoryExists(seriesFolder) || VfsSafeDelete.PathExistsWithoutFollowing(seriesFolder))
                            {
                                errors.Add($"Failed to delete orphaned folder {seriesFolder}");
                                return;
                            }

                            VfsArtworkOwnership.ForgetLedgersUnderRoot(seriesFolder);
                            Interlocked.Increment(ref orphanedFolders);
                            Interlocked.Increment(ref orphanedSeriesFoldersRemoved);
                            removed.Add($"[Orphaned Series] {seriesFolder}");

                            if (parsedFolderId > 0)
                                foreach (var rootDict in blueprint.Values)
                                    if (rootDict.TryRemove(parsedFolderId, out _))
                                        Interlocked.Exchange(ref blueprintUpdated, 1);
                        }
                        catch (Exception exception)
                        {
                            errors.Add($"Failed to delete orphaned folder {seriesFolder}: {exception.Message}");
                        }
                        return;
                    }

                    Interlocked.Increment(ref seriesChecked);
                    if (isMovieRoot)
                        Interlocked.Increment(ref movieSeriesChecked);
                    else
                        Interlocked.Increment(ref tvSeriesChecked);

                    IEnumerable<string> filesToAudit;
                    try
                    {
                        filesToAudit = VfsSafeDelete.EnumerateFilesWithoutFollowing(seriesFolder);
                    }
                    catch (Exception exception)
                    {
                        errors.Add($"Failed to enumerate series folder {seriesFolder}: {exception.Message}");
                        return;
                    }

                    foreach (string file in filesToAudit)
                        try
                        {
                            if (fileSystem.GetStat(file, followSymbolicLinks: false) is not SymbolicLinkStat)
                                continue;
                            if (fileSystem.GetFileStat(file) is not null)
                                continue;

                            if (!VfsArtworkOwnership.HasVerifiedOwnership(file, fileSystem))
                            {
                                logger.LogWarning("VFS Audit: Preserving broken symlink '{Path}' because Relay ownership could not be established", file);
                                continue;
                            }

                            VfsShared.DeleteSymbolicLink(fileSystem, file);
                            Interlocked.Increment(ref brokenLinks);
                            if (isMovieRoot)
                                Interlocked.Increment(ref movieBrokenLinksRemoved);
                            else
                                Interlocked.Increment(ref tvBrokenLinksRemoved);
                            removed.Add($"[Broken Link] {file}");
                        }
                        catch (Exception exception)
                        {
                            errors.Add($"Failed to process file {file}: {exception.Message}");
                        }

                    foreach (var subDir in fileSystem.GetDirectoryPaths(seriesFolder, recursiveOptions, cancellationToken).OrderByDescending(dir => dir.Length))
                        try
                        {
                            if (!VfsSafeDelete.IsReparsePoint(subDir) && fileSystem.IsDirectoryEmpty(subDir) && VfsArtworkOwnership.TryDeleteOwnedEmptyDirectory(subDir, fileSystem, logger))
                            {
                                Interlocked.Increment(ref orphanedFolders);
                                Interlocked.Increment(ref emptySubfoldersRemoved);
                                removed.Add($"[Empty Folder] {subDir}");
                            }
                        }
                        catch { }
                }
                finally
                {
                    rootProgress.Increment();
                }
            });
        }

        AuditRoot(rootName, validFolderIds, isMovieRoot: false);
        stagedProgress.NextStage();
        AuditRoot(movieRootName, validMovieFolders, isMovieRoot: true);
        stagedProgress.Complete();

        if (blueprintUpdated > 0)
            VfsShared.SaveBlueprint(blueprint);

        stopwatch.Stop();
        logger.LogInformation(
            "VFS Audit: Task finished -> seriesChecked={Checked}, brokenLinksRemoved={Broken}, orphanedFoldersRemoved={Orphaned} in {Elapsed}ms.",
            seriesChecked,
            brokenLinks,
            orphanedFolders,
            stopwatch.ElapsedMilliseconds
        );
        return new VfsAuditResult(
            seriesChecked,
            brokenLinks,
            orphanedFolders,
            [.. removed.OrderBy(item => item)],
            [.. errors.OrderBy(item => item)],
            stopwatch.Elapsed,
            tvSeriesChecked,
            movieSeriesChecked,
            tvBrokenLinksRemoved,
            movieBrokenLinksRemoved,
            orphanedSeriesFoldersRemoved,
            emptySubfoldersRemoved
        );
    }

    #endregion
}
