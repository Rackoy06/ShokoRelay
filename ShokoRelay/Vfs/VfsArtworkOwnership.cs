using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.FileSystem;

namespace ShokoRelay.Vfs;

/// <summary>Tracks VFS links created by Relay so cleanup can remove owned entries without touching physical media or user-created files.</summary>
public static class VfsArtworkOwnership
{
    private const string LedgerVersionHeader = "#vfs-artwork-v2";
    private const string OwnerHeaderPrefix = "#owner:";
    private const string DirectoryHeaderPrefix = "#dir:";
    private static readonly object LedgerGate = new();

    /// <summary>Invoked for each directory about to be created. Intended for tests that simulate a concurrent creator.</summary>
    internal static Action<string>? CreateOwnedDirectoryCreatingForTests;

    /// <summary>Records a generated VFS destination for later cleanup.</summary>
    /// <param name="vfsSeriesPath">The VFS series or movie folder that owns the link.</param>
    /// <param name="destinationPath">The generated VFS path.</param>
    /// <param name="sourcePath">The physical file that was linked.</param>
    /// <param name="fileSystem">Shoko file system service used to read the current identity.</param>
    public static void Record(string vfsSeriesPath, string destinationPath, string sourcePath, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(vfsSeriesPath) || string.IsNullOrWhiteSpace(destinationPath) || string.IsNullOrWhiteSpace(sourcePath) || fileSystem == null)
            return;
        if (!TryCreateEntry(destinationPath, sourcePath, fileSystem, out var entry))
            return;

        lock (LedgerGate)
        {
            RecordInLedger(vfsSeriesPath, entry);
            string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(vfsSeriesPath));
            if (!string.IsNullOrWhiteSpace(parent))
                RecordInLedger(parent, entry);
        }
    }

    /// <summary>Creates a directory when needed and records Relay ownership for folders that did not previously exist.</summary>
    /// <param name="vfsSeriesPath">The VFS series, movie, or destination folder that owns the directory.</param>
    /// <param name="directoryPath">The directory Relay needs to exist.</param>
    /// <param name="fileSystem">Shoko file system service used to create the directory and read its identity.</param>
    public static void CreateOwnedDirectory(string vfsSeriesPath, string directoryPath, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || fileSystem == null)
            return;

        string fullPath = Path.GetFullPath(directoryPath);
        var pending = new Stack<string>();
        for (string? current = fullPath; !string.IsNullOrWhiteSpace(current) && !VfsSafeDelete.IsFilesystemRoot(current); current = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(current)))
        {
            if (VfsSafeDelete.PathExistsWithoutFollowing(current))
                break;
            pending.Push(current);
        }

        string ownerPath = string.IsNullOrWhiteSpace(vfsSeriesPath) ? fullPath : vfsSeriesPath;
        while (pending.Count > 0)
        {
            string created = pending.Pop();
            CreateOwnedDirectoryCreatingForTests?.Invoke(created);

            bool createdByRelay = false;
            try
            {
                createdByRelay = VfsSafeDelete.TryCreateNewDirectory(created);
            }
            catch
            {
                createdByRelay = false;
            }

            if (!createdByRelay && !VfsSafeDelete.PathExistsWithoutFollowing(created))
            {
                try
                {
                    fileSystem.CreateDirectory(created);
                }
                catch
                {
                    // Leave the directory unowned if it cannot be created exclusively or through the filesystem abstraction.
                }
            }

            if (createdByRelay && VfsSafeDelete.PathExistsWithoutFollowing(created) && Directory.Exists(created) && !VfsSafeDelete.IsReparsePoint(created))
                RecordDirectory(ownerPath, created, fileSystem);
        }

        if (!VfsSafeDelete.PathExistsWithoutFollowing(fullPath))
            fileSystem.CreateDirectory(fullPath);
    }

    /// <summary>Records a directory created by Relay so later cleanup can distinguish it from a user-created folder.</summary>
    /// <param name="vfsSeriesPath">The VFS series, movie, or destination folder that owns the directory.</param>
    /// <param name="directoryPath">The directory Relay created.</param>
    /// <param name="fileSystem">Shoko file system service used to read the current identity.</param>
    public static void RecordDirectory(string vfsSeriesPath, string directoryPath, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(vfsSeriesPath) || string.IsNullOrWhiteSpace(directoryPath) || fileSystem == null)
            return;
        if (!TryCreateDirectoryEntry(directoryPath, fileSystem, out var entry))
            return;

        lock (LedgerGate)
        {
            RecordDirectoryInLedger(vfsSeriesPath, entry);
            string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(vfsSeriesPath));
            if (!string.IsNullOrWhiteSpace(parent))
                RecordDirectoryInLedger(parent, entry);
        }
    }

    /// <summary>Returns whether a directory is a Relay-created folder whose live identity still matches the ledger.</summary>
    /// <param name="directoryPath">The directory to inspect.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <returns><c>true</c> when a valid directory ownership record exists and the live check succeeds.</returns>
    public static bool IsOwnedDirectory(string directoryPath, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || fileSystem == null)
            return false;

        try
        {
            string fullPath = Path.GetFullPath(directoryPath);
            if (!VfsSafeDelete.PathExistsWithoutFollowing(fullPath) || VfsSafeDelete.IsReparsePoint(fullPath) || !Directory.Exists(fullPath))
                return false;

            foreach (string folder in EnumerateLedgerFoldersIncludingSelf(fullPath))
            {
                if (LoadDirectories(folder).TryGetValue(fullPath, out var recorded) && DirectoryIdentityMatches(fullPath, recorded, fileSystem))
                    return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    /// <summary>Deletes an empty directory only when Relay ownership can be verified.</summary>
    /// <param name="directoryPath">The empty directory proposed for deletion.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <param name="logger">Optional logger used to report preserved directories.</param>
    /// <returns><c>true</c> when the owned empty directory was removed.</returns>
    public static bool TryDeleteOwnedEmptyDirectory(string directoryPath, IFileSystem fileSystem, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || fileSystem == null)
            return false;

        try
        {
            if (!VfsSafeDelete.PathExistsWithoutFollowing(directoryPath))
                return true;
            if (VfsSafeDelete.IsReparsePoint(directoryPath) || !Directory.Exists(directoryPath) || Directory.EnumerateFileSystemEntries(directoryPath).Any())
                return false;
            if (!IsOwnedDirectory(directoryPath, fileSystem))
            {
                logger?.LogWarning("VFS: Preserving empty directory '{Path}' because Relay ownership could not be established", directoryPath);
                return false;
            }

            Directory.Delete(directoryPath, recursive: false);
            return !VfsSafeDelete.PathExistsWithoutFollowing(directoryPath);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Loads the generated artwork records previously stored for a VFS folder.</summary>
    /// <param name="vfsSeriesPath">The VFS series or movie folder.</param>
    /// <returns>The recorded generated artwork entries keyed by destination path.</returns>
    public static Dictionary<string, ArtworkOwnershipEntry> Load(string vfsSeriesPath)
    {
        lock (LedgerGate)
            return LoadUnlocked(vfsSeriesPath);
    }

    /// <summary>Replaces the ownership ledger with the artwork paths that should remain after a refresh or rebuild.</summary>
    /// <param name="vfsSeriesPath">The VFS series or movie folder.</param>
    /// <param name="remainingPaths">Artwork paths that are still expected.</param>
    /// <param name="fileSystem">Shoko file system service used to refresh identities for remaining links.</param>
    public static void Replace(string vfsSeriesPath, IEnumerable<string> remainingPaths, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(vfsSeriesPath) || fileSystem == null)
            return;

        lock (LedgerGate)
        {
            var previous = LoadUnlocked(vfsSeriesPath);
            var remaining = new Dictionary<string, ArtworkOwnershipEntry>(VfsShared.PathComparer);
            foreach (string path in remainingPaths.Where(path => !string.IsNullOrWhiteSpace(path)))
            {
                string fullPath = Path.GetFullPath(path);
                if (!fileSystem.FileExists(fullPath) && fileSystem.GetStat(fullPath, followSymbolicLinks: false) is null)
                    continue;

                if (previous.TryGetValue(fullPath, out var existing) && TryRefreshEntry(existing, fileSystem, out var refreshed))
                    remaining[fullPath] = refreshed;
                else if (TryCreateEntry(fullPath, existing?.SourcePath ?? string.Empty, fileSystem, out var created) && !string.IsNullOrWhiteSpace(created.SourcePath))
                    remaining[fullPath] = created;
            }

            SaveUnlocked(vfsSeriesPath, remaining, LoadDirectoriesUnlocked(vfsSeriesPath));
            ReconcileParentUnlocked(vfsSeriesPath, remaining);
        }
    }

    /// <summary>Returns whether a VFS artwork path is a Relay-generated link rather than a user-managed physical file.</summary>
    /// <param name="path">The VFS file path.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <param name="physicalArtwork">Physical artwork files that must survive cleanup.</param>
    /// <param name="ownedEntries">Previously recorded generated artwork entries.</param>
    /// <returns><c>true</c> when ownership of the current file can be established confidently.</returns>
    public static bool IsGeneratedArtwork(string path, IFileSystem fileSystem, IReadOnlySet<string> physicalArtwork, IReadOnlyDictionary<string, ArtworkOwnershipEntry> ownedEntries)
    {
        if (string.IsNullOrWhiteSpace(path) || physicalArtwork.Contains(path))
            return false;

        try
        {
            var current = fileSystem.GetStat(path, followSymbolicLinks: false);
            if (current is null)
                return false;

            ownedEntries.TryGetValue(Path.GetFullPath(path), out var recorded);
            return HasVerifiedOwnership(path, fileSystem, recorded);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Returns whether an existing destination may be replaced by a new Relay artwork or media link.</summary>
    /// <param name="destination">The existing destination path.</param>
    /// <param name="source">The intended source path.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <returns><c>true</c> when the destination is absent, already correct, or a replaceable Relay-owned link.</returns>
    public static bool CanReplaceDestination(string destination, string source, IFileSystem fileSystem)
    {
        try
        {
            var existing = fileSystem.GetStat(destination, followSymbolicLinks: false);
            if (existing is null)
                return true;

            if (existing is FileStat fileStat && fileSystem.GetFileStat(source) is { } sourceStat && fileStat.Identity == sourceStat.Identity)
                return true;

            return HasVerifiedOwnership(destination, fileSystem);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Returns whether a VFS path has a valid ownership record and the current file still matches that record.</summary>
    /// <param name="path">The VFS file path.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <returns><c>true</c> when a valid ledger record exists and the live ownership check succeeds.</returns>
    public static bool HasVerifiedOwnership(string path, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(path) || fileSystem == null)
            return false;

        try
        {
            string fullPath = Path.GetFullPath(path);
            foreach (string folder in EnumerateLedgerFolders(fullPath))
            {
                if (Load(folder).TryGetValue(fullPath, out var recorded) && HasVerifiedOwnership(fullPath, fileSystem, recorded))
                    return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    /// <summary>Removes stale generated artwork links from a VFS folder without deleting physical media artwork or unrelated user files.</summary>
    /// <param name="vfsSeriesPath">The VFS series or movie folder.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <param name="expectedFiles">Artwork and sidecar paths that must remain.</param>
    /// <param name="physicalArtwork">Physical artwork files that must survive cleanup.</param>
    /// <param name="episodeBaseNames">Episode base names used to recognise renamed episode artwork.</param>
    /// <param name="logger">Optional logger used to report ambiguous links that were preserved.</param>
    /// <returns>The number of removed generated artwork links.</returns>
    public static int RemoveStaleGeneratedArtwork(
        string vfsSeriesPath,
        IFileSystem fileSystem,
        IReadOnlySet<string> expectedFiles,
        IReadOnlySet<string> physicalArtwork,
        IReadOnlySet<string>? episodeBaseNames = null,
        ILogger? logger = null
    )
    {
        if (string.IsNullOrWhiteSpace(vfsSeriesPath) || !fileSystem.DirectoryExists(vfsSeriesPath))
            return 0;

        var owned = Load(vfsSeriesPath);
        int removed = 0;
        var listing = new FileSystemListingOptions { Recursive = true };
        foreach (string file in fileSystem.GetFilePaths(vfsSeriesPath, listing))
        {
            if (expectedFiles.Contains(file) || physicalArtwork.Contains(file))
                continue;

            var kind = LocalArtworkPolicy.Classify(Path.GetFileName(file), episodeBaseNames);
            if (kind == LocalArtworkPolicy.ArtworkKind.NotArtwork && !owned.ContainsKey(Path.GetFullPath(file)))
                continue;
            if (!IsGeneratedArtwork(file, fileSystem, physicalArtwork, owned))
            {
                if (IsAmbiguousLink(file, fileSystem))
                    logger?.LogWarning("VFS: Preserving ambiguous artwork entry '{Path}' because Relay ownership could not be established", file);
                continue;
            }

            try
            {
                fileSystem.DeleteFile(file);
                removed++;
            }
            catch
            {
                // Leave the file in place if the generated link cannot be removed.
            }
        }

        var remaining = expectedFiles.Where(path => IsArtworkPath(path, episodeBaseNames) && PathStillPresent(path, fileSystem)).ToList();
        remaining.AddRange(owned.Keys.Where(path => PathStillPresent(path, fileSystem) && !IsArtworkPath(path, episodeBaseNames)));
        Replace(vfsSeriesPath, remaining, fileSystem);
        return removed;
    }

    /// <summary>Rewrites ownership records for a series folder after an incremental rebuild cleanup.</summary>
    /// <param name="vfsSeriesPath">The VFS series or movie folder.</param>
    /// <param name="expectedFiles">Files that should remain after the rebuild.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <param name="episodeBaseNames">Episode base names used to recognise renamed episode artwork.</param>
    public static void ReconcileSeriesOwnership(string vfsSeriesPath, IReadOnlySet<string> expectedFiles, IFileSystem fileSystem, IReadOnlySet<string>? episodeBaseNames = null) =>
        Replace(vfsSeriesPath, expectedFiles.Where(path => PathStillPresent(path, fileSystem)), fileSystem);

    /// <summary>Deletes a VFS entry only when a valid ownership record and live check succeed.</summary>
    /// <param name="path">The VFS file or link path.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <param name="logger">Optional logger used to report preserved entries.</param>
    /// <returns><c>true</c> when the owned entry was removed.</returns>
    public static bool TryDeleteOwnedEntry(string path, IFileSystem fileSystem, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(path) || fileSystem == null)
            return false;

        try
        {
            if (!HasVerifiedOwnership(path, fileSystem))
            {
                if (VfsSafeDelete.PathExistsWithoutFollowing(path))
                    logger?.LogWarning("VFS: Preserving unowned or ambiguous entry '{Path}' because Relay ownership could not be established", path);
                return false;
            }

            if (VfsSafeDelete.IsReparsePoint(path) && File.GetAttributes(path).HasFlag(FileAttributes.Directory))
                fileSystem.DeleteDirectory(path, recursive: false);
            else
                fileSystem.DeleteFile(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Removes verified Relay-owned entries under a folder without following reparse points or deleting unowned content.</summary>
    /// <param name="rootPath">The VFS folder to clean.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <param name="logger">Optional logger used to report preserved entries.</param>
    /// <returns><c>true</c> when no unexpected content remains under the folder.</returns>
    public static bool RemoveOwnedEntries(string rootPath, IFileSystem fileSystem, ILogger? logger = null)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || fileSystem == null || !VfsSafeDelete.PathExistsWithoutFollowing(rootPath))
            return true;

        if (VfsSafeDelete.IsReparsePoint(rootPath))
            return TryDeleteOwnedEntry(rootPath, fileSystem, logger);

        bool leftover = false;
        foreach (string entry in VfsSafeDelete.EnumerateEntriesWithoutFollowing(rootPath))
        {
            if (VfsSafeDelete.IsReparsePoint(entry))
            {
                if (!TryDeleteOwnedEntry(entry, fileSystem, logger))
                    leftover = true;
                continue;
            }

            if (Directory.Exists(entry))
            {
                if (!RemoveOwnedEntries(entry, fileSystem, logger))
                    leftover = true;
                if (!TryDeleteOwnedEmptyDirectory(entry, fileSystem, logger) && VfsSafeDelete.PathExistsWithoutFollowing(entry))
                    leftover = true;
                continue;
            }

            if (!TryDeleteOwnedEntry(entry, fileSystem, logger))
                leftover = true;
        }

        return !leftover;
    }

    /// <summary>Removes ownership records for a VFS root after that root has been confirmed cleaned.</summary>
    /// <param name="vfsRootPath">The VFS root whose records should be discarded.</param>
    public static void ForgetLedgersUnderRoot(string vfsRootPath)
    {
        if (string.IsNullOrWhiteSpace(vfsRootPath))
            return;

        lock (LedgerGate)
        {
            string root = Path.GetFullPath(vfsRootPath);
            foreach (string owner in LoadIndexUnlocked())
            {
                if (!IsSameOrUnder(owner, root))
                    continue;
                TryDeleteLedgerFile(LedgerPath(owner));
            }

            string directory = LedgerDirectory();
            if (Directory.Exists(directory))
            {
                foreach (string ledgerFile in Directory.GetFiles(directory, "*.txt"))
                {
                    if (TryReadOwner(ledgerFile, out string? owner) && owner != null && IsSameOrUnder(owner, root))
                        TryDeleteLedgerFile(ledgerFile);
                }
            }

            SaveIndexUnlocked(LoadIndexUnlocked().Where(owner => !IsSameOrUnder(owner, root)));
        }
    }

    /// <summary>Returns the ledger file path for a VFS folder. Intended for tests and diagnostics.</summary>
    /// <param name="vfsSeriesPath">The VFS series, movie, or root folder.</param>
    /// <returns>The absolute ledger file path.</returns>
    internal static string GetLedgerPath(string vfsSeriesPath) => LedgerPath(vfsSeriesPath);

    private static void RecordInLedger(string vfsSeriesPath, ArtworkOwnershipEntry entry)
    {
        var owned = LoadUnlocked(vfsSeriesPath);
        owned[entry.DestinationPath] = entry;
        SaveUnlocked(vfsSeriesPath, owned, LoadDirectoriesUnlocked(vfsSeriesPath));
    }

    private static void RecordDirectoryInLedger(string vfsSeriesPath, DirectoryOwnershipEntry entry)
    {
        var directories = LoadDirectoriesUnlocked(vfsSeriesPath);
        directories[entry.DirectoryPath] = entry;
        SaveUnlocked(vfsSeriesPath, LoadUnlocked(vfsSeriesPath), directories);
    }

    private static Dictionary<string, DirectoryOwnershipEntry> LoadDirectories(string vfsSeriesPath)
    {
        lock (LedgerGate)
            return LoadDirectoriesUnlocked(vfsSeriesPath);
    }

    private static Dictionary<string, ArtworkOwnershipEntry> LoadUnlocked(string vfsSeriesPath)
    {
        var owned = new Dictionary<string, ArtworkOwnershipEntry>(VfsShared.PathComparer);
        string ledgerPath = LedgerPath(vfsSeriesPath);
        if (!File.Exists(ledgerPath))
            return owned;

        try
        {
            foreach (string rawLine in File.ReadAllLines(ledgerPath))
            {
                string line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
                    continue;
                if (TryParseEntry(line, out var entry))
                    owned[entry.DestinationPath] = entry;
            }
        }
        catch
        {
            // A missing, corrupt, or unreadable ledger does not authorise deletion.
            return new Dictionary<string, ArtworkOwnershipEntry>(VfsShared.PathComparer);
        }

        return owned;
    }

    private static void ReconcileParentUnlocked(string vfsSeriesPath, Dictionary<string, ArtworkOwnershipEntry> remaining)
    {
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(vfsSeriesPath));
        if (string.IsNullOrWhiteSpace(parent))
            return;

        var parentOwned = LoadUnlocked(parent);
        foreach (string path in parentOwned.Keys.Where(path => IsSameOrUnder(path, vfsSeriesPath)).ToList())
            parentOwned.Remove(path);
        foreach (var entry in remaining.Values)
            parentOwned[entry.DestinationPath] = entry;
        SaveUnlocked(parent, parentOwned, LoadDirectoriesUnlocked(parent));
    }

    private static bool HasVerifiedOwnership(string path, IFileSystem fileSystem, ArtworkOwnershipEntry? recorded)
    {
        if (recorded is null || recorded.IsLegacyPathOnly || string.IsNullOrWhiteSpace(recorded.SourcePath))
            return false;

        var current = fileSystem.GetStat(path, followSymbolicLinks: false);
        if (current is SymbolicLinkStat symlink)
            return IsOwnedSymlink(path, symlink, fileSystem, recorded);
        return current is FileStat vfsStat && SourceStillMatches(vfsStat, recorded, fileSystem);
    }

    private static bool IsOwnedSymlink(string path, SymbolicLinkStat symlink, IFileSystem fileSystem, ArtworkOwnershipEntry recorded)
    {
        string? resolved = ResolveSymlinkTarget(path, symlink, fileSystem);
        if (!string.IsNullOrWhiteSpace(recorded.LinkTarget) && string.Equals(NormalizeLinkTarget(symlink.Target), NormalizeLinkTarget(recorded.LinkTarget), VfsShared.PathComparison))
            return true;
        if (!string.IsNullOrWhiteSpace(recorded.SourcePath) && resolved != null && string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(recorded.SourcePath), VfsShared.PathComparison))
            return true;
        if (!string.IsNullOrWhiteSpace(recorded.SourcePath) && fileSystem.FileExists(recorded.SourcePath) && fileSystem.GetFileStat(recorded.SourcePath) is { } sourceStat)
        {
            var followed = fileSystem.GetFileStat(path);
            if (followed != null && followed.Identity == sourceStat.Identity)
                return true;
        }

        return false;
    }

    /// <summary>Returns whether an unexpected VFS path is a hard link or symbolic link whose ownership is not proven.</summary>
    /// <param name="path">The VFS file path.</param>
    /// <param name="fileSystem">Shoko file system service.</param>
    /// <returns><c>true</c> when the path is a link that must be preserved until ownership is established.</returns>
    public static bool IsAmbiguousLink(string path, IFileSystem fileSystem)
    {
        try
        {
            var current = fileSystem.GetStat(path, followSymbolicLinks: false);
            if (current is SymbolicLinkStat)
                return true;
            return current is FileStat { LinkCount: > 1 };
        }
        catch
        {
            return true;
        }
    }

    private static IEnumerable<string> EnumerateLedgerFolders(string path)
    {
        string? folder = Path.GetDirectoryName(path);
        while (!string.IsNullOrWhiteSpace(folder))
        {
            yield return folder;
            string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder));
            if (string.IsNullOrWhiteSpace(parent) || string.Equals(parent, folder, VfsShared.PathComparison))
                yield break;
            folder = parent;
        }
    }

    private static IEnumerable<string> EnumerateLedgerFoldersIncludingSelf(string path)
    {
        yield return Path.GetFullPath(path);
        foreach (string folder in EnumerateLedgerFolders(path))
            yield return folder;
    }

    private static bool SourceStillMatches(FileStat vfsStat, ArtworkOwnershipEntry recorded, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(recorded.SourcePath) || !fileSystem.FileExists(recorded.SourcePath))
            return false;
        return fileSystem.GetFileStat(recorded.SourcePath) is { } sourceStat && vfsStat.Identity == sourceStat.Identity;
    }

    private static bool TryCreateEntry(string destinationPath, string sourcePath, IFileSystem fileSystem, out ArtworkOwnershipEntry entry)
    {
        entry = null!;
        try
        {
            string fullDestination = Path.GetFullPath(destinationPath);
            var stat = fileSystem.GetStat(fullDestination, followSymbolicLinks: false);
            if (stat is null)
                return false;

            string kind = stat is SymbolicLinkStat ? "symlink" : "hardlink";
            string? linkTarget = stat is SymbolicLinkStat symlink ? symlink.Target : null;
            entry = new ArtworkOwnershipEntry(fullDestination, Path.GetFullPath(sourcePath), kind, stat.Identity.VolumeID, stat.Identity.UniqueID, linkTarget, IsLegacyPathOnly: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryRefreshEntry(ArtworkOwnershipEntry existing, IFileSystem fileSystem, out ArtworkOwnershipEntry refreshed)
    {
        refreshed = existing;
        if (existing.IsLegacyPathOnly || string.IsNullOrWhiteSpace(existing.SourcePath))
            return false;
        return TryCreateEntry(existing.DestinationPath, existing.SourcePath, fileSystem, out refreshed);
    }

    private static bool TryParseEntry(string line, out ArtworkOwnershipEntry entry)
    {
        entry = null!;
        if (!line.Contains('\t'))
        {
            string legacyPath = Path.GetFullPath(line);
            entry = new ArtworkOwnershipEntry(legacyPath, string.Empty, "legacy", string.Empty, string.Empty, null, IsLegacyPathOnly: true);
            return true;
        }

        string[] parts = line.Split('\t');
        if (parts.Length < 5)
            return false;

        entry = new ArtworkOwnershipEntry(
            Path.GetFullPath(parts[0]),
            string.IsNullOrWhiteSpace(parts[1]) ? string.Empty : Path.GetFullPath(parts[1]),
            parts[2],
            parts[3],
            parts[4],
            parts.Length > 5 && !string.IsNullOrWhiteSpace(parts[5]) ? parts[5] : null,
            IsLegacyPathOnly: false
        );
        return true;
    }

    private static bool IsArtworkPath(string path, IReadOnlySet<string>? episodeBaseNames) => LocalArtworkPolicy.Classify(Path.GetFileName(path), episodeBaseNames) != LocalArtworkPolicy.ArtworkKind.NotArtwork;

    private static bool PathStillPresent(string path, IFileSystem fileSystem) => fileSystem.GetStat(path, followSymbolicLinks: false) is not null;

    private static string? ResolveSymlinkTarget(string path, SymbolicLinkStat symlink, IFileSystem fileSystem)
    {
        try
        {
            if (fileSystem.ResolveSymbolicLink(path) is { Length: > 0 } resolved)
                return Path.GetFullPath(resolved);
            if (string.IsNullOrWhiteSpace(symlink.Target))
                return null;
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, symlink.Target));
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeLinkTarget(string? target) => (target ?? string.Empty).Replace('\\', '/');

    private static bool IsSameOrUnder(string path, string root)
    {
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return string.Equals(fullPath, fullRoot, VfsShared.PathComparison) || VfsShared.IsPathUnderDirectory(fullPath, fullRoot);
    }

    private static string LedgerDirectory()
    {
        string cacheRoot = string.IsNullOrWhiteSpace(CacheDirectory) ? Path.Combine(Path.GetTempPath(), "ShokoRelay") : CacheDirectory;
        string directory = Path.Combine(cacheRoot, "vfs-artwork");
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch
        {
            // A blocked cache path must not throw into VFS cleanup; callers treat a missing ledger as unowned.
        }

        return directory;
    }

    private static string LedgerPath(string vfsSeriesPath)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(vfsSeriesPath))));
        return Path.Combine(LedgerDirectory(), hash + ".txt");
    }

    private static string IndexPath() => Path.Combine(LedgerDirectory(), "index.txt");

    private static void SaveUnlocked(string vfsSeriesPath, Dictionary<string, ArtworkOwnershipEntry> owned, Dictionary<string, DirectoryOwnershipEntry>? directories = null)
    {
        string ledgerPath = LedgerPath(vfsSeriesPath);
        string tempPath = ledgerPath + ".tmp";
        try
        {
            directories ??= LoadDirectoriesUnlocked(vfsSeriesPath);
            var lines = new List<string> { LedgerVersionHeader, OwnerHeaderPrefix + Path.GetFullPath(vfsSeriesPath) };
            lines.AddRange(directories.Values.OrderBy(entry => entry.DirectoryPath, VfsShared.PathComparer).Select(FormatDirectoryEntry));
            lines.AddRange(owned.Values.OrderBy(entry => entry.DestinationPath, VfsShared.PathComparer).Select(FormatEntry));
            File.WriteAllLines(tempPath, lines);
            File.Move(tempPath, ledgerPath, overwrite: true);
            RememberOwnerUnlocked(vfsSeriesPath);
        }
        catch
        {
            TryDeleteLedgerFile(tempPath);
            // Ownership tracking is best-effort; live identity and symlink checks still protect cleanup.
        }
    }

    private static string FormatEntry(ArtworkOwnershipEntry entry) => string.Join('\t', entry.DestinationPath, entry.SourcePath, entry.Kind, entry.VolumeID, entry.UniqueID, entry.LinkTarget ?? string.Empty);

    private static string FormatDirectoryEntry(DirectoryOwnershipEntry entry) => DirectoryHeaderPrefix + string.Join('\t', entry.DirectoryPath, entry.VolumeID, entry.UniqueID);

    private static Dictionary<string, DirectoryOwnershipEntry> LoadDirectoriesUnlocked(string vfsSeriesPath)
    {
        var directories = new Dictionary<string, DirectoryOwnershipEntry>(VfsShared.PathComparer);
        string ledgerPath = LedgerPath(vfsSeriesPath);
        if (!File.Exists(ledgerPath))
            return directories;

        try
        {
            foreach (string rawLine in File.ReadAllLines(ledgerPath))
            {
                string line = rawLine.Trim();
                if (!line.StartsWith(DirectoryHeaderPrefix, StringComparison.Ordinal))
                    continue;
                if (TryParseDirectoryEntry(line[DirectoryHeaderPrefix.Length..], out var entry))
                    directories[entry.DirectoryPath] = entry;
            }
        }
        catch
        {
            return new Dictionary<string, DirectoryOwnershipEntry>(VfsShared.PathComparer);
        }

        return directories;
    }

    private static bool TryCreateDirectoryEntry(string directoryPath, IFileSystem fileSystem, out DirectoryOwnershipEntry entry)
    {
        entry = null!;
        try
        {
            string fullPath = Path.GetFullPath(directoryPath);
            if (!VfsSafeDelete.PathExistsWithoutFollowing(fullPath) || VfsSafeDelete.IsReparsePoint(fullPath))
                return false;

            var stat = fileSystem.GetDirectoryStat(fullPath, followSymbolicLinks: false);
            if (stat is null)
                return false;

            entry = new DirectoryOwnershipEntry(fullPath, stat.Identity.VolumeID, stat.Identity.UniqueID);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseDirectoryEntry(string line, out DirectoryOwnershipEntry entry)
    {
        entry = null!;
        string[] parts = line.Split('\t');
        if (parts.Length < 3 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]) || string.IsNullOrWhiteSpace(parts[2]))
            return false;

        entry = new DirectoryOwnershipEntry(Path.GetFullPath(parts[0]), parts[1], parts[2]);
        return true;
    }

    private static bool DirectoryIdentityMatches(string path, DirectoryOwnershipEntry recorded, IFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(recorded.VolumeID) || string.IsNullOrWhiteSpace(recorded.UniqueID))
            return false;

        var current = fileSystem.GetDirectoryStat(path, followSymbolicLinks: false);
        return current != null
            && string.Equals(current.Identity.VolumeID, recorded.VolumeID, StringComparison.OrdinalIgnoreCase)
            && string.Equals(current.Identity.UniqueID, recorded.UniqueID, StringComparison.OrdinalIgnoreCase);
    }

    private static HashSet<string> LoadIndexUnlocked()
    {
        var owners = new HashSet<string>(VfsShared.PathComparer);
        string indexPath = IndexPath();
        if (!File.Exists(indexPath))
            return owners;

        try
        {
            foreach (string line in File.ReadAllLines(indexPath))
                if (!string.IsNullOrWhiteSpace(line))
                    owners.Add(Path.GetFullPath(line.Trim()));
        }
        catch
        {
            return owners;
        }

        return owners;
    }

    private static void RememberOwnerUnlocked(string vfsSeriesPath)
    {
        var owners = LoadIndexUnlocked();
        if (!owners.Add(Path.GetFullPath(vfsSeriesPath)))
            return;
        SaveIndexUnlocked(owners);
    }

    private static void SaveIndexUnlocked(IEnumerable<string> owners)
    {
        string indexPath = IndexPath();
        string tempPath = indexPath + ".tmp";
        try
        {
            File.WriteAllLines(tempPath, owners.OrderBy(path => path, VfsShared.PathComparer));
            File.Move(tempPath, indexPath, overwrite: true);
        }
        catch
        {
            TryDeleteLedgerFile(tempPath);
        }
    }

    private static bool TryReadOwner(string ledgerFile, out string? owner)
    {
        owner = null;
        try
        {
            foreach (string line in File.ReadLines(ledgerFile))
            {
                if (line.StartsWith(OwnerHeaderPrefix, StringComparison.Ordinal))
                {
                    owner = Path.GetFullPath(line[OwnerHeaderPrefix.Length..].Trim());
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    private static void TryDeleteLedgerFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Leave a leftover ledger file rather than failing cleanup.
        }
    }
}

/// <summary>A recorded VFS artwork destination and the source identity needed to verify it later.</summary>
/// <param name="DestinationPath">The generated VFS artwork path.</param>
/// <param name="SourcePath">The physical artwork file that was linked.</param>
/// <param name="Kind">The recorded link kind.</param>
/// <param name="VolumeID">The volume identity captured when the link was recorded.</param>
/// <param name="UniqueID">The file identity captured when the link was recorded.</param>
/// <param name="LinkTarget">The recorded symbolic-link target, if any.</param>
/// <param name="IsLegacyPathOnly">Whether this entry came from a path-only legacy ledger.</param>
public sealed record ArtworkOwnershipEntry(string DestinationPath, string SourcePath, string Kind, string VolumeID, string UniqueID, string? LinkTarget, bool IsLegacyPathOnly);

/// <summary>A recorded VFS directory created by Relay and the identity needed to verify it later.</summary>
/// <param name="DirectoryPath">The generated VFS directory path.</param>
/// <param name="VolumeID">The volume identity captured when the directory was recorded.</param>
/// <param name="UniqueID">The directory identity captured when the directory was recorded.</param>
public sealed record DirectoryOwnershipEntry(string DirectoryPath, string VolumeID, string UniqueID);
