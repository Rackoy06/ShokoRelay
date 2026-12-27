using System.Runtime.InteropServices;

namespace ShokoRelay.Vfs;

/// <summary>Deletes Relay-managed virtual directories without following symbolic links into original media.</summary>
public static class VfsSafeDelete
{
    /// <summary>Returns whether <paramref name="path"/> is a filesystem root and therefore unsafe to delete.</summary>
    /// <param name="path">The path to inspect.</param>
    /// <returns><c>true</c> when the path is empty or a filesystem root.</returns>
    public static bool IsFilesystemRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return true;

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Returns whether a candidate path is a numeric series or episode folder directly under a VFS root.</summary>
    /// <param name="candidatePath">The folder proposed for deletion.</param>
    /// <param name="vfsRootPath">The managed VFS root that must contain the folder.</param>
    /// <param name="folderId">The expected numeric folder name.</param>
    /// <returns><c>true</c> when the path is inside the VFS root and named for <paramref name="folderId"/>.</returns>
    public static bool IsManagedVfsFolder(string candidatePath, string vfsRootPath, int folderId)
    {
        if (folderId <= 0 || string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(vfsRootPath) || IsFilesystemRoot(candidatePath) || IsFilesystemRoot(vfsRootPath))
            return false;

        string fullCandidate = Path.GetFullPath(candidatePath);
        string fullRoot = Path.GetFullPath(vfsRootPath);
        if (!VfsShared.IsPathUnderDirectory(fullCandidate, fullRoot))
            return false;

        return int.TryParse(Path.GetFileName(fullCandidate), out int parsedId) && parsedId == folderId;
    }

    /// <summary>Enumerates the immediate children of a directory without following reparse points.</summary>
    /// <param name="path">The directory to inspect.</param>
    /// <returns>The child paths, or an empty sequence when the path is missing or is itself a reparse point.</returns>
    public static IEnumerable<string> EnumerateEntriesWithoutFollowing(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path) || IsReparsePoint(path))
            return [];

        try
        {
            return Directory.EnumerateFileSystemEntries(path).ToArray();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Enumerates files and file links under a directory without following directory reparse points.</summary>
    /// <param name="rootPath">The directory to inspect.</param>
    /// <returns>The discovered file and file-link paths.</returns>
    public static IEnumerable<string> EnumerateFilesWithoutFollowing(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !PathExistsWithoutFollowing(rootPath))
            yield break;

        if (IsReparsePoint(rootPath))
        {
            if (!File.GetAttributes(rootPath).HasFlag(FileAttributes.Directory))
                yield return rootPath;
            yield break;
        }

        var pending = new Stack<string>();
        pending.Push(rootPath);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            foreach (string entry in EnumerateEntriesWithoutFollowing(current))
            {
                if (IsReparsePoint(entry))
                {
                    if (!File.GetAttributes(entry).HasFlag(FileAttributes.Directory))
                        yield return entry;
                    continue;
                }

                if (Directory.Exists(entry))
                    pending.Push(entry);
                else
                    yield return entry;
            }
        }
    }

    /// <summary>Returns whether a path is a regular file rather than a directory or reparse point.</summary>
    /// <param name="path">The path to inspect.</param>
    /// <returns><c>true</c> when the path exists as a regular file.</returns>
    public static bool IsRegularFile(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            return !attributes.HasFlag(FileAttributes.Directory) && !attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Deletes a directory tree, removing symbolic links without following them into their targets.</summary>
    /// <param name="path">The directory or directory link to delete.</param>
    public static void DeleteDirectoryTree(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || IsFilesystemRoot(path))
            throw new InvalidOperationException($"Refusing to delete unsafe path '{path}'.");

        if (!PathExistsWithoutFollowing(path))
            return;

        if (IsReparsePoint(path))
        {
            DeleteReparsePoint(path);
            return;
        }

        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            if (IsReparsePoint(entry))
                DeleteReparsePoint(entry);
            else if (Directory.Exists(entry))
                DeleteDirectoryTree(entry);
            else
                File.Delete(entry);
        }

        Directory.Delete(path, recursive: false);
    }

    /// <summary>Returns whether a path exists as a file, directory, or reparse point without following links.</summary>
    /// <param name="path">The path to inspect.</param>
    /// <returns><c>true</c> when the path exists.</returns>
    public static bool PathExistsWithoutFollowing(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Returns whether a path is a symbolic link, junction, or other reparse point.</summary>
    /// <param name="path">The path to inspect.</param>
    /// <returns><c>true</c> when the path is a reparse point.</returns>
    public static bool IsReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Creates a directory only when it does not already exist.</summary>
    /// <param name="path">The directory path to create.</param>
    /// <returns><c>true</c> when this call created the directory; otherwise, <c>false</c>.</returns>
    public static bool TryCreateNewDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || PathExistsWithoutFollowing(path))
            return false;

        if (OperatingSystem.IsWindows())
        {
            if (CreateDirectoryWindows(path, IntPtr.Zero))
                return true;

            int error = Marshal.GetLastWin32Error();
            if (error is 183 or 80) // ERROR_ALREADY_EXISTS / ERROR_FILE_EXISTS
                return false;

            throw new IOException($"Unable to create directory '{path}'.", Marshal.GetExceptionForHR(Marshal.GetHRForLastWin32Error()));
        }

        if (mkdir(path, Convert.ToUInt32("777", 8)) == 0)
            return true;

        int unixError = Marshal.GetLastPInvokeError();
        if (unixError == 17) // EEXIST
            return false;

        throw new IOException($"Unable to create directory '{path}'.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectoryWindows(string lpPathName, IntPtr lpSecurityAttributes);

    [DllImport("libc", SetLastError = true)]
    private static extern int mkdir(string pathname, uint mode);

    /// <summary>Deletes a reparse point without following it to the target.</summary>
    /// <param name="path">The link path to delete.</param>
    private static void DeleteReparsePoint(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.Directory))
            Directory.Delete(path, recursive: false);
        else
            File.Delete(path);
    }
}
