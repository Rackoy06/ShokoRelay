namespace ShokoRelay.Vfs;

/// <summary>Selects the VFS folder that owns a series or movie artwork refresh.</summary>
public static class VfsArtworkFolders
{
    /// <summary>Resolves the TV VFS folder for a primary series ID.</summary>
    /// <param name="vfsPaths">Candidate VFS folders for the series.</param>
    /// <param name="primaryId">The primary Shoko series ID.</param>
    /// <param name="rootFolderName">The TV VFS root folder name.</param>
    /// <returns>The matching TV folder, or <c>null</c> when it is missing.</returns>
    public static string? ResolveTvFolder(IEnumerable<string> vfsPaths, int primaryId, string rootFolderName) =>
        vfsPaths.FirstOrDefault(path => Path.GetFileName(path).Equals(primaryId.ToString(), StringComparison.OrdinalIgnoreCase) && path.Contains(rootFolderName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Resolves the movie VFS folder for an episode ID.</summary>
    /// <param name="vfsPaths">Candidate VFS folders for the series.</param>
    /// <param name="episodeId">The Shoko episode ID used as the movie folder name.</param>
    /// <param name="movieRootName">The movie VFS root folder name.</param>
    /// <returns>The matching movie folder, or <c>null</c> when it is missing.</returns>
    public static string? ResolveMovieFolder(IEnumerable<string> vfsPaths, string episodeId, string movieRootName) =>
        vfsPaths.FirstOrDefault(path => Path.GetFileName(path).Equals(episodeId, StringComparison.OrdinalIgnoreCase) && path.Contains(movieRootName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Resolves the artwork folder for one mapped file without falling back to an unrelated VFS path.</summary>
    /// <param name="vfsPaths">Candidate VFS folders for the series.</param>
    /// <param name="primaryId">The primary Shoko series ID.</param>
    /// <param name="episodeId">The mapped episode ID.</param>
    /// <param name="rootFolderName">The TV VFS root folder name.</param>
    /// <param name="movieRootName">The movie VFS root folder name.</param>
    /// <param name="preferMovieFolder">Whether this mapping belongs to the movie VFS.</param>
    /// <returns>The matching folder, or <c>null</c> when the expected folder is missing.</returns>
    public static string? ResolveMappingFolder(IEnumerable<string> vfsPaths, int primaryId, string episodeId, string rootFolderName, string movieRootName, bool preferMovieFolder)
    {
        if (preferMovieFolder)
            return ResolveMovieFolder(vfsPaths, episodeId, movieRootName) ?? ResolveTvFolder(vfsPaths, primaryId, rootFolderName);
        return ResolveTvFolder(vfsPaths, primaryId, rootFolderName);
    }
}
