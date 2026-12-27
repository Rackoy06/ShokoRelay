using System.Runtime.InteropServices;
using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.FileSystem.Services;

namespace ShokoRelay.Tests;

internal sealed class TestFileSystem : IFileSystem
{
    public bool DirectoryExists(string? path) => !string.IsNullOrEmpty(path) && Directory.Exists(path);

    public bool FileExists(string? path) => !string.IsNullOrEmpty(path) && (File.Exists(path) || new FileInfo(path).LinkTarget != null);

    public bool IsDirectoryEmpty(string path) => !Directory.EnumerateFileSystemEntries(path).Any();

    public long GetFileSize(string path) => new FileInfo(path).Length;

    public FileStat? GetFileStat(string? path, bool followSymbolicLinks = true)
    {
        if (string.IsNullOrEmpty(path) || !FileExists(path))
            return null;

        string resolved = followSymbolicLinks ? ResolveExisting(path) : path;
        return File.Exists(resolved) && new FileInfo(resolved).LinkTarget == null ? CreateFileStat(resolved)
            : followSymbolicLinks ? null
            : File.Exists(path) ? CreateFileStat(path)
            : null;
    }

    public DirectoryStat? GetDirectoryStat(string? path, bool followSymbolicLinks = true) =>
        !string.IsNullOrEmpty(path) && Directory.Exists(path)
            ? new DirectoryStat
            {
                Path = path,
                Identity = ReadIdentity(path),
                LinkCount = 1,
                LastWriteTime = Directory.GetLastWriteTimeUtc(path),
                LastAccessTime = Directory.GetLastAccessTimeUtc(path),
            }
            : null;

    public FileSystemStat? GetStat(string? path, bool followSymbolicLinks = true)
    {
        if (string.IsNullOrEmpty(path))
            return null;

        var info = new FileInfo(path);
        if (info.LinkTarget != null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint) && !Directory.Exists(path)))
        {
            return new SymbolicLinkStat
            {
                Path = path,
                Target = info.LinkTarget,
                IsDirectoryLink = false,
                Identity = TryReadIdentity(path),
                LinkCount = 1,
                LastWriteTime = info.Exists ? info.LastWriteTimeUtc : DateTime.UtcNow,
                LastAccessTime = info.Exists ? info.LastAccessTimeUtc : DateTime.UtcNow,
            };
        }

        if (File.Exists(path))
            return CreateFileStat(path);
        if (Directory.Exists(path))
            return GetDirectoryStat(path, followSymbolicLinks);
        return null;
    }

    public string[] GetFilePaths(string path, FileSystemListingOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(path))
            return [];
        var search = options?.Recursive == true ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        IEnumerable<string> files = Directory.GetFiles(path, "*", search);
        if (options?.Extensions is { Count: > 0 } extensions)
            files = files.Where(file => extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase));
        return [.. files];
    }

    public string[] GetDirectoryPaths(string path, FileSystemListingOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(path))
            return [];
        var search = options?.Recursive == true ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        return Directory.GetDirectories(path, "*", search);
    }

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);

    public void DeleteFile(string path) => File.Delete(path);

    public void DeleteDirectory(string path, bool recursive) => Directory.Delete(path, recursive);

    public void CreateHardLink(string source, string destination)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!CreateHardLinkWindows(destination, source, IntPtr.Zero))
                throw new IOException($"Hard link failed: {Marshal.GetLastWin32Error()}");
            return;
        }

        var start = new System.Diagnostics.ProcessStartInfo("ln") { CreateNoWindow = true, UseShellExecute = false };
        start.ArgumentList.Add(source);
        start.ArgumentList.Add(destination);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException("Unable to start ln.");
        process.WaitForExit();
        if (process.ExitCode != 0 || !File.Exists(destination))
            throw new IOException("Hard link creation failed.");
    }

    public void CreateSymbolicLink(string target, string destination, bool? isDirectory = null) => File.CreateSymbolicLink(destination, target);

    public string? ResolveSymbolicLink(string? path, bool returnFinalTarget = true)
    {
        if (string.IsNullOrEmpty(path))
            return null;

        var info = new FileInfo(path);
        return info.LinkTarget == null ? path : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path) ?? "", info.LinkTarget));
    }

    public string? ReadSymbolicLink(string path) => new FileInfo(path).LinkTarget;

    public FileStream OpenRead(string path) => File.OpenRead(path);

    public FileStream OpenFile(string path, FileMode mode, FileAccess access, FileShare share) => new(path, mode, access, share);

    public FileStream OpenFile(string path, FileStreamOptions options) => new(path, options);

    public bool CanCreateSymbolicLinks(string path) => true;

    public void CopyFile(string source, string destination, bool overwrite) => File.Copy(source, destination, overwrite);

    public void MoveFile(string source, string destination, bool overwrite) => File.Move(source, destination, overwrite);

    public void MoveDirectory(string source, string destination, bool overwrite) => Directory.Move(source, destination);

    public FileInfo? GetFileInfo(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;

        var info = new FileInfo(path);
        return info.Exists || info.LinkTarget != null ? info : null;
    }

    public DirectoryInfo? GetDirectoryInfo(string? path) => !string.IsNullOrEmpty(path) && Directory.Exists(path) ? new DirectoryInfo(path) : null;

    public FileSystemInfo? GetFileSystemInfo(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        if (Directory.Exists(path))
            return new DirectoryInfo(path);

        var info = new FileInfo(path);
        return info.Exists || info.LinkTarget != null ? info : null;
    }

    public VolumeMount? GetVolumeMount(string? path) => null;

    public VolumeStat? GetVolumeStat(string? path) => null;

    public IReadOnlyList<VolumeMount> GetVolumeMounts(bool includeHidden = false, bool includeNetwork = false) => [];

    public IReadOnlyList<FileSystemEntry> GetFileEntries(string path, FileSystemListingOptions? options = null, CancellationToken cancellationToken = default) => [];

    public IReadOnlyList<FileSystemEntry> GetDirectoryEntries(string path, FileSystemListingOptions? options = null, CancellationToken cancellationToken = default) => [];

    public IReadOnlyList<FileSystemEntry> GetFileSystemEntries(string path, FileSystemListingOptions? options = null, CancellationToken cancellationToken = default) => [];

    public IReadOnlyDictionary<string, IReadOnlyList<FileSystemEntry>> GetFileEntriesByDirectory(
        IEnumerable<string> paths,
        FileSystemListingOptions? options = null,
        CancellationToken cancellationToken = default
    ) => new Dictionary<string, IReadOnlyList<FileSystemEntry>>();

    public IReadOnlyDictionary<string, IReadOnlyList<FileSystemEntry>> GetDirectoryEntriesByDirectory(
        IEnumerable<string> paths,
        FileSystemListingOptions? options = null,
        CancellationToken cancellationToken = default
    ) => new Dictionary<string, IReadOnlyList<FileSystemEntry>>();

    public IReadOnlyDictionary<string, IReadOnlyList<FileSystemEntry>> GetFileSystemEntriesByDirectory(
        IEnumerable<string> paths,
        FileSystemListingOptions? options = null,
        CancellationToken cancellationToken = default
    ) => new Dictionary<string, IReadOnlyList<FileSystemEntry>>();

    private static FileStat CreateFileStat(string path)
    {
        var info = new FileInfo(path);
        return new FileStat
        {
            Path = path,
            Size = info.Exists ? info.Length : 0,
            LastWriteTime = info.Exists ? info.LastWriteTimeUtc : DateTime.UtcNow,
            LastAccessTime = info.Exists ? info.LastAccessTimeUtc : DateTime.UtcNow,
            Identity = ReadIdentity(path),
            LinkCount = ReadLinkCount(path),
        };
    }

    private static string ResolveExisting(string path) => new FileInfo(path).LinkTarget is { } target ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path) ?? "", target)) : path;

    private static StatIdentity TryReadIdentity(string path)
    {
        try
        {
            return ReadIdentity(path);
        }
        catch
        {
            return new StatIdentity("missing", path);
        }
    }

    private static StatIdentity ReadIdentity(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var handle = OpenIdentityHandle(path);
            if (!GetFileInformationByHandle(handle, out var info))
                return new StatIdentity("win", path);
            return new StatIdentity(info.VolumeSerialNumber.ToString("X"), $"{info.FileIndexHigh:X8}{info.FileIndexLow:X8}");
        }

        if (TryReadUnixStat(path, out string device, out string inode, out _))
            return new StatIdentity(device, inode);

        throw new IOException($"Unable to read filesystem identity for '{path}'.");
    }

    private static long ReadLinkCount(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using var handle = OpenIdentityHandle(path);
            return GetFileInformationByHandle(handle, out var info) ? info.NumberOfLinks : 1;
        }

        return TryReadUnixStat(path, out _, out _, out long linkCount) ? linkCount : 1;
    }

    private static bool TryReadUnixStat(string path, out string device, out string inode, out long linkCount)
    {
        device = string.Empty;
        inode = string.Empty;
        linkCount = 1;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("stat")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("%d %i %h");
            start.ArgumentList.Add(path);
            using var process = System.Diagnostics.Process.Start(start);
            if (process == null)
                return false;
            string output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            string[] parts = output.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (process.ExitCode != 0 || parts.Length < 3)
                return false;
            device = parts[0];
            inode = parts[1];
            return long.TryParse(parts[2], out linkCount);
        }
        catch
        {
            return false;
        }
    }

    private static Microsoft.Win32.SafeHandles.SafeFileHandle OpenIdentityHandle(string path)
    {
        const uint readAttributes = 0x0080;
        const uint shareAll = 0x00000001 | 0x00000002 | 0x00000004;
        const uint openExisting = 3;
        const uint backupSemantics = 0x02000000;
        var handle = CreateFileWindows(path, readAttributes, shareAll, IntPtr.Zero, openExisting, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new IOException($"Unable to read filesystem identity for '{path}'.");
        return handle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLinkWindows(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileWindows(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
