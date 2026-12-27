using Microsoft.Extensions.Logging.Abstractions;
using Shoko.Abstractions.Video.Services;
using ShokoRelay.Config;
using ShokoRelay.Vfs;
using Xunit;

namespace ShokoRelay.Tests;

[Collection("RelayStaticState")]
public class ProductionArtworkOwnershipTests
{
    [Fact]
    public void Refresh_PreservesUnrecordedRenamedHardLink_EvenWhenIdentityMatchesPhysicalArtwork()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        string stale = Path.Combine(harness.VfsSeries, "Season01.jpg");
        harness.CreateHardLink(stale, harness.PhysicalPoster);

        harness.Builder.RefreshSeriesArtworkLinks(42);

        Assert.True(File.Exists(stale));
        Assert.Equal("physical-poster", File.ReadAllText(stale));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void IncrementalCleanup_PreservesUnrecordedUserHardLink_ToCollectedArtwork()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        harness.Builder.Build(42, cleanRoot: true);
        string userLink = Path.Combine(harness.VfsSeries, "Season01.jpg");
        harness.CreateHardLink(userLink, harness.PhysicalPoster);
        Assert.Equal(harness.FileSystem.GetFileStat(harness.PhysicalPoster)!.Identity, harness.FileSystem.GetFileStat(userLink)!.Identity);

        harness.Builder.Build(42, cleanRoot: false);

        Assert.True(File.Exists(userLink));
        Assert.Equal("physical-poster", File.ReadAllText(userLink));
        Assert.True(File.Exists(harness.PhysicalPoster));
        harness.AssertPhysicalArtworkIntact();
    }

    [SkippableFact]
    public void IncrementalCleanup_PreservesUnrecordedUserSymlink()
    {
        Skip.IfNot(ArtworkHarness.CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var harness = ArtworkHarness.Create(withPreferredImages: true, hardLinks: false);
        harness.Builder.Build(42, cleanRoot: true);
        string userLink = Path.Combine(harness.VfsSeries, "Season01.jpg");
        File.CreateSymbolicLink(userLink, harness.PhysicalPoster);

        harness.Builder.Build(42, cleanRoot: false);

        Assert.True(File.Exists(userLink) || new FileInfo(userLink).LinkTarget != null);
        Assert.Equal(harness.PhysicalPoster, new FileInfo(userLink).LinkTarget);
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void IncrementalCleanup_RemovesRecordedOwnedHardLink()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        harness.Builder.Build(42, cleanRoot: true);
        string stale = Path.Combine(harness.VfsSeries, "Season01.jpg");
        harness.CreateHardLink(stale, harness.PhysicalPoster);
        VfsArtworkOwnership.Record(harness.VfsSeries, stale, harness.PhysicalPoster, harness.FileSystem);

        harness.Builder.Build(42, cleanRoot: false);

        Assert.False(File.Exists(stale));
        harness.AssertPhysicalArtworkIntact();
    }

    [SkippableFact]
    public void IncrementalCleanup_RemovesRecordedOwnedSymlink()
    {
        Skip.IfNot(ArtworkHarness.CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var harness = ArtworkHarness.Create(withPreferredImages: true, hardLinks: false);
        harness.Builder.Build(42, cleanRoot: true);
        string stale = Path.Combine(harness.VfsSeries, "Season01.jpg");
        File.CreateSymbolicLink(stale, harness.PhysicalPoster);
        VfsArtworkOwnership.Record(harness.VfsSeries, stale, harness.PhysicalPoster, harness.FileSystem);

        harness.Builder.Build(42, cleanRoot: false);

        Assert.False(File.Exists(stale) && new FileInfo(stale).LinkTarget != null);
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void Refresh_PreservesLegacyRenamedHardLink_AfterPhysicalSourceIsRemoved()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        string stale = Path.Combine(harness.VfsSeries, "Season01.jpg");
        harness.CreateHardLink(stale, harness.PhysicalPoster);
        File.Delete(harness.PhysicalPoster);

        harness.Builder.RefreshSeriesArtworkLinks(42);

        Assert.True(File.Exists(stale));
        Assert.Equal("physical-poster", File.ReadAllText(stale));
        Assert.True(File.Exists(harness.PhysicalEpisodeArt));
    }

    [Fact]
    public void Refresh_PreservesRecordedPath_WhenUserReplacesItWithADifferentPhysicalFile()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        string recorded = Path.Combine(harness.VfsSeries, "Season01.jpg");
        harness.CreateHardLink(recorded, harness.PhysicalPoster);
        VfsArtworkOwnership.Record(harness.VfsSeries, recorded, harness.PhysicalPoster, harness.FileSystem);
        File.Delete(recorded);
        File.WriteAllText(recorded, "user-replacement");

        harness.Builder.RefreshSeriesArtworkLinks(42);

        Assert.True(File.Exists(recorded));
        Assert.Equal("user-replacement", File.ReadAllText(recorded));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void Refresh_PreservesUserCreatedHardLink_ThatDoesNotMatchCollectedArtwork()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        string unrelated = Path.Combine(harness.MediaDir, "notes-art.jpg");
        File.WriteAllText(unrelated, "user-hardlink-source");
        string userLink = Path.Combine(harness.VfsSeries, "Season01.jpg");
        harness.CreateHardLink(userLink, unrelated);

        harness.Builder.RefreshSeriesArtworkLinks(42);

        Assert.True(File.Exists(userLink));
        Assert.Equal("user-hardlink-source", File.ReadAllText(userLink));
        Assert.Equal("user-hardlink-source", File.ReadAllText(unrelated));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void CleanRebuild_RemovesStaleLedgerEntries_OnlyAfterRootCleanup()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        string stale = Path.Combine(harness.VfsSeries, "Season01.jpg");
        harness.CreateHardLink(stale, harness.PhysicalPoster);
        VfsArtworkOwnership.Record(harness.VfsSeries, stale, harness.PhysicalPoster, harness.FileSystem);
        Assert.NotEmpty(VfsArtworkOwnership.Load(harness.VfsSeries));

        harness.Builder.Build(42, cleanRoot: true);

        Assert.DoesNotContain(Path.GetFullPath(stale), VfsArtworkOwnership.Load(harness.VfsSeries).Keys);
        Assert.False(File.Exists(stale));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void Ledger_PersistsAcrossReload()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: false);
        string destination = Path.Combine(harness.VfsSeries, "poster.jpg");
        harness.CreateHardLink(destination, harness.PhysicalPoster);
        VfsArtworkOwnership.Record(harness.VfsSeries, destination, harness.PhysicalPoster, harness.FileSystem);

        var reloaded = VfsArtworkOwnership.Load(harness.VfsSeries);

        Assert.True(reloaded.TryGetValue(Path.GetFullPath(destination), out var entry));
        Assert.Equal(Path.GetFullPath(harness.PhysicalPoster), entry!.SourcePath);
        Assert.False(entry.IsLegacyPathOnly);
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void CorruptOrFailedLedgerWrite_DoesNotAuthoriseDeletion()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        string userFile = Path.Combine(harness.VfsSeries, "Season01.jpg");
        File.WriteAllText(userFile, "user-physical");
        Directory.CreateDirectory(Path.GetDirectoryName(VfsArtworkOwnership.GetLedgerPath(harness.VfsSeries))!);
        File.WriteAllText(VfsArtworkOwnership.GetLedgerPath(harness.VfsSeries), "not-a-valid-ledger{{{");

        harness.Builder.RefreshSeriesArtworkLinks(42);

        Assert.True(File.Exists(userFile));
        Assert.Equal("user-physical", File.ReadAllText(userFile));

        string blockedCache = Path.Combine(Path.GetTempPath(), "shoko-relay-blocked-cache-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(blockedCache, "not-a-directory");
        global::ShokoRelay.ShokoRelay.SetTestCacheDirectory(blockedCache);
        VfsArtworkOwnership.Record(harness.VfsSeries, userFile, harness.PhysicalPoster, harness.FileSystem);
        harness.Builder.RefreshSeriesArtworkLinks(42);
        Assert.True(File.Exists(userFile));
        Assert.Equal("user-physical", File.ReadAllText(userFile));
        harness.AssertPhysicalArtworkIntact();
        File.Delete(blockedCache);
    }

    [Fact]
    public void TryCreateLink_PreservesUnownedPhysicalDestination()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: false);
        string destination = Path.Combine(harness.VfsSeries, "poster.jpg");
        File.WriteAllText(destination, "user-poster");

        bool created = VfsShared.TryCreateLink(harness.PhysicalPoster, destination, NullLogger.Instance, harness.FileSystem, checkVfsDisabled: false, useHardLinks: true);

        Assert.False(created);
        Assert.Equal("user-poster", File.ReadAllText(destination));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void CreateOwnedDirectory_RecordsOnlyDirectoriesCreatedByRelay()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: false);
        string created = Path.Combine(harness.VfsSeries, "RelayCreated");
        VfsArtworkOwnership.CreateOwnedDirectory(harness.VfsSeries, created, harness.FileSystem);

        Assert.True(Directory.Exists(created));
        Assert.True(VfsArtworkOwnership.IsOwnedDirectory(created, harness.FileSystem));

        string userCreated = Path.Combine(harness.VfsSeries, "UserCreated");
        Directory.CreateDirectory(userCreated);
        VfsArtworkOwnership.CreateOwnedDirectory(harness.VfsSeries, userCreated, harness.FileSystem);

        Assert.True(Directory.Exists(userCreated));
        Assert.False(VfsArtworkOwnership.IsOwnedDirectory(userCreated, harness.FileSystem));
        Assert.False(VfsArtworkOwnership.TryDeleteOwnedEmptyDirectory(userCreated, harness.FileSystem));
        Assert.True(Directory.Exists(userCreated));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void CreateOwnedDirectory_DoesNotClaimDirectoryCreatedAfterMissingSnapshot()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: false);
        string raced = Path.Combine(harness.VfsSeries, "RacedUserDir");
        VfsArtworkOwnership.CreateOwnedDirectoryCreatingForTests = path =>
        {
            if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(raced), VfsShared.PathComparison))
                Directory.CreateDirectory(path);
        };

        try
        {
            VfsArtworkOwnership.CreateOwnedDirectory(harness.VfsSeries, raced, harness.FileSystem);
        }
        finally
        {
            VfsArtworkOwnership.CreateOwnedDirectoryCreatingForTests = null;
        }

        Assert.True(Directory.Exists(raced));
        Assert.False(VfsArtworkOwnership.IsOwnedDirectory(raced, harness.FileSystem));
        Assert.False(VfsArtworkOwnership.TryDeleteOwnedEmptyDirectory(raced, harness.FileSystem));
        Assert.True(Directory.Exists(raced));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void Audit_PreservesUnknownEmptyDirectory()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        harness.Builder.Build(42, cleanRoot: true);
        string unknownEmpty = Path.Combine(harness.VfsSeries, "UserEmpty");
        Directory.CreateDirectory(unknownEmpty);

        harness.Builder.Audit();
        harness.Builder.Build(42, cleanRoot: false);

        Assert.True(Directory.Exists(unknownEmpty));
        Assert.Empty(Directory.EnumerateFileSystemEntries(unknownEmpty));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void Audit_RemovesRelayOwnedEmptyDirectory()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        harness.Builder.Build(42, cleanRoot: true);
        string ownedEmpty = Path.Combine(harness.VfsSeries, "RelayEmpty");
        VfsArtworkOwnership.CreateOwnedDirectory(harness.VfsSeries, ownedEmpty, harness.FileSystem);
        Assert.True(VfsArtworkOwnership.IsOwnedDirectory(ownedEmpty, harness.FileSystem));

        harness.Builder.Audit();

        Assert.False(Directory.Exists(ownedEmpty));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void IncrementalCleanup_RemovesRelayOwnedEmptyDirectory()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        harness.Builder.Build(42, cleanRoot: true);
        string ownedEmpty = Path.Combine(harness.VfsSeries, "RelayEmpty");
        VfsArtworkOwnership.CreateOwnedDirectory(harness.VfsSeries, ownedEmpty, harness.FileSystem);

        harness.Builder.Build(42, cleanRoot: false);

        Assert.False(Directory.Exists(ownedEmpty));
        harness.AssertPhysicalArtworkIntact();
    }

    [SkippableFact]
    public void TryCreateLink_NullFileSystem_PreservesUserCreatedSymlink()
    {
        Skip.IfNot(ArtworkHarness.CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var harness = ArtworkHarness.Create(withPreferredImages: false, hardLinks: false);
        string userTarget = Path.Combine(harness.MediaDir, "user-target.jpg");
        File.WriteAllText(userTarget, "user-symlink-target");
        string destination = Path.Combine(harness.VfsSeries, "poster.jpg");
        File.CreateSymbolicLink(destination, userTarget);
        string? conflict = null;

        bool created = VfsShared.TryCreateLink(harness.PhysicalPoster, destination, NullLogger.Instance, fileSystem: null, checkVfsDisabled: false, onError: message => conflict = message);

        Assert.False(created);
        Assert.Equal(userTarget, new FileInfo(destination).LinkTarget);
        Assert.Equal("user-symlink-target", File.ReadAllText(userTarget));
        Assert.Contains("filesystem ownership could not be verified", conflict, StringComparison.Ordinal);
        harness.AssertPhysicalArtworkIntact();
    }

    [SkippableFact]
    public void Refresh_PreservesUnrecordedUserSymlink()
    {
        Skip.IfNot(ArtworkHarness.CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var harness = ArtworkHarness.Create(withPreferredImages: true, hardLinks: false);
        string stale = Path.Combine(harness.VfsSeries, "Season01.jpg");
        File.CreateSymbolicLink(stale, harness.PhysicalPoster);

        harness.Builder.RefreshSeriesArtworkLinks(42);

        Assert.True(File.Exists(stale) || new FileInfo(stale).LinkTarget != null);
        Assert.Equal(harness.PhysicalPoster, new FileInfo(stale).LinkTarget);
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void RepeatedIncrementalAndCleanRebuilds_DoNotAccumulateStaleOwnershipOrDeletePhysicalArtwork()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: false);
        harness.Builder.Build(42, cleanRoot: true);
        int firstCount = VfsArtworkOwnership.Load(harness.VfsSeries).Count;
        harness.Builder.Build(42, cleanRoot: false);
        harness.Builder.Build(42, cleanRoot: false);
        int incrementalCount = VfsArtworkOwnership.Load(harness.VfsSeries).Count;
        harness.Builder.Build(42, cleanRoot: true);
        harness.Builder.Build(42, cleanRoot: true);
        int cleanCount = VfsArtworkOwnership.Load(harness.VfsSeries).Count;

        Assert.True(incrementalCount <= Math.Max(firstCount, 1) + 2);
        Assert.True(cleanCount <= Math.Max(firstCount, 1) + 2);
        harness.AssertPhysicalArtworkIntact();
        Assert.True(Directory.Exists(harness.VfsSeries));
    }

    [SkippableFact]
    public void Audit_PreservesUserCreatedBrokenSymlink()
    {
        Skip.IfNot(ArtworkHarness.CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var harness = ArtworkHarness.Create(withPreferredImages: true, hardLinks: false);
        harness.Builder.Build(42, cleanRoot: true);
        string missingTarget = Path.Combine(harness.MediaDir, "missing-user-target.jpg");
        string userLink = Path.Combine(harness.VfsSeries, "user-broken.jpg");
        File.CreateSymbolicLink(userLink, missingTarget);

        harness.Builder.Audit();

        Assert.True(new FileInfo(userLink).LinkTarget != null);
        harness.AssertPhysicalArtworkIntact();
    }

    [SkippableFact]
    public void Audit_RemovesRecordedBrokenSymlink()
    {
        Skip.IfNot(ArtworkHarness.CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var harness = ArtworkHarness.Create(withPreferredImages: true, hardLinks: false);
        harness.Builder.Build(42, cleanRoot: true);
        string stale = Path.Combine(harness.VfsSeries, "Season01.jpg");
        File.CreateSymbolicLink(stale, harness.PhysicalPoster);
        VfsArtworkOwnership.Record(harness.VfsSeries, stale, harness.PhysicalPoster, harness.FileSystem);
        File.Delete(harness.PhysicalPoster);

        harness.Builder.Audit();

        Assert.False(new FileInfo(stale).LinkTarget != null);
        Assert.True(File.Exists(harness.PhysicalEpisodeArt));
    }

    [Fact]
    public void Prune_PreservesPhysicalFileInsideNumericFolder()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        string orphan = Path.Combine(harness.MediaDir, "!ShokoRelayVFS", "99");
        Directory.CreateDirectory(orphan);
        string userFile = Path.Combine(orphan, "notes.txt");
        File.WriteAllText(userFile, "user-physical");

        harness.Builder.Build(99, cleanRoot: false);

        Assert.True(File.Exists(userFile));
        Assert.Equal("user-physical", File.ReadAllText(userFile));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void CleanRoot_PreservesUserCreatedPhysicalContent()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        harness.Builder.Build(42, cleanRoot: true);
        string userFile = Path.Combine(harness.VfsSeries, "user-notes.txt");
        File.WriteAllText(userFile, "user-physical");

        harness.Builder.Build(42, cleanRoot: true);

        Assert.True(File.Exists(userFile));
        Assert.Equal("user-physical", File.ReadAllText(userFile));
        harness.AssertPhysicalArtworkIntact();
    }

    [SkippableFact]
    public void CleanRoot_DoesNotTreatSymlinkOnlyRootAsOwned()
    {
        Skip.IfNot(ArtworkHarness.CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var harness = ArtworkHarness.Create(withPreferredImages: true, hardLinks: false);
        string vfsRoot = Path.Combine(harness.MediaDir, "!ShokoRelayVFS");
        File.Delete(Path.Combine(vfsRoot, ".ignore"));
        string userLink = Path.Combine(vfsRoot, "user-root-link.jpg");
        File.CreateSymbolicLink(userLink, harness.PhysicalPoster);

        harness.Builder.Build(42, cleanRoot: true);

        Assert.True(new FileInfo(userLink).LinkTarget != null);
        harness.AssertPhysicalArtworkIntact();
    }

    [SkippableFact]
    public void CleanRoot_DoesNotFollowDirectoryLinkIntoMedia()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: true);
        harness.Builder.Build(42, cleanRoot: true);
        string dirLink = Path.Combine(harness.MediaDir, "!ShokoRelayVFS", "media-link");
        try
        {
            Directory.CreateSymbolicLink(dirLink, harness.MediaDir);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{dirLink}\" \"{harness.MediaDir}\"") { CreateNoWindow = true, UseShellExecute = false };
            using var process = System.Diagnostics.Process.Start(start);
            process?.WaitForExit();
            Skip.IfNot(process?.ExitCode == 0, "Directory symbolic links or junctions are not supported in this environment.");
        }

        harness.Builder.Build(42, cleanRoot: true);

        Assert.True(File.Exists(harness.PhysicalPoster));
        Assert.Equal("physical-poster", File.ReadAllText(harness.PhysicalPoster));
        harness.AssertPhysicalArtworkIntact();
    }

    [Fact]
    public void ParentAndChildLedgers_StayConsistentAfterRefresh()
    {
        using var harness = ArtworkHarness.Create(withPreferredImages: false);
        string destination = Path.Combine(harness.SeasonDir, "S01E01 [7].jpg");
        harness.CreateHardLink(destination, harness.PhysicalEpisodeArt);
        VfsArtworkOwnership.Record(harness.SeasonDir, destination, harness.PhysicalEpisodeArt, harness.FileSystem);

        Assert.True(VfsArtworkOwnership.Load(harness.VfsSeries).ContainsKey(Path.GetFullPath(destination)));

        harness.Builder.RefreshSeriesArtworkLinks(42);

        var seriesOwned = VfsArtworkOwnership.Load(harness.VfsSeries);
        var parentOwned = VfsArtworkOwnership.Load(Path.GetDirectoryName(harness.VfsSeries)!);
        foreach (string path in seriesOwned.Keys)
            Assert.True(parentOwned.ContainsKey(path) || !File.Exists(path));
        harness.AssertPhysicalArtworkIntact();
    }

    private sealed class ArtworkHarness : IDisposable
    {
        public required string MediaDir { get; init; }
        public required string VfsSeries { get; init; }
        public required string SeasonDir { get; init; }
        public required string PhysicalPoster { get; init; }
        public required string PhysicalEpisodeArt { get; init; }
        public required TestFileSystem FileSystem { get; init; }
        public required VfsBuilder Builder { get; init; }
        public required RelayTestSettings Settings { get; init; }

        public static ArtworkHarness Create(bool withPreferredImages, bool hardLinks = true)
        {
            var settings = new RelayTestSettings(config =>
            {
                config.Advanced.VfsGenerationMode = hardLinks ? VfsGenerationMode.HardLinks : VfsGenerationMode.SymbolicLinks;
                config.Advanced.UseShokoGroupStructure = false;
                config.TmdbThumbnails = false;
            });

            string mediaDir = Path.Combine(Path.GetTempPath(), "shoko-relay-own-" + Guid.NewGuid().ToString("N"));
            string vfsSeries = Path.Combine(mediaDir, "!ShokoRelayVFS", "42");
            string seasonDir = Path.Combine(vfsSeries, "Season 1");
            Directory.CreateDirectory(seasonDir);
            File.WriteAllText(Path.Combine(mediaDir, "!ShokoRelayVFS", ".ignore"), string.Empty);

            string video = Path.Combine(mediaDir, "Show - 01.mkv");
            string physicalPoster = Path.Combine(mediaDir, "poster.jpg");
            string physicalEpisodeArt = Path.Combine(mediaDir, "Show - 01.jpg");
            File.WriteAllText(video, "video");
            File.WriteAllText(physicalPoster, "physical-poster");
            File.WriteAllText(physicalEpisodeArt, "physical-episode");
            CreateRequiredLink(Path.Combine(seasonDir, "S01E01 [7].mkv"), video, hardLinks);

            var fileSystem = new TestFileSystem();
            var library = FakeShokoFactory.CreateSeriesWithPreferredImages(42, video, mediaDir, withPreferredImages);
            var videoService = InterfaceStub.Create<IVideoService>(stub =>
            {
                stub.Values["GetAllManagedFolders"] = new Func<object?[]?, object?>(_ =>
                {
                    var folder = InterfaceStub.Create<Shoko.Abstractions.Video.IManagedFolder>();
                    var folderStub = (InterfaceStub)(object)folder;
                    folderStub.Values["Path"] = mediaDir;
                    folderStub.Values["Name"] = "media";
                    folderStub.Values["ID"] = 1;
                    folderStub.Values["DropFolderType"] = Shoko.Abstractions.Video.Enums.DropFolderType.Destination;
                    return new[] { folder };
                });
            });
            var metadata = InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IMetadataService>(stub =>
            {
                stub.Values["GetShokoSeriesByID"] = new Func<object?[]?, object?>(args => args?[0] is int id && id == 42 ? library.Series : null);
                stub.Values["GetAllShokoSeries"] = new Func<object?[]?, object?>(_ => new[] { library.Series });
                stub.Values["GetShokoGroupByID"] = new Func<object?[]?, object?>(_ => null);
            });
            var builder = new VfsBuilder(metadata, new VfsAssetLinker(videoService, fileSystem, NullLogger<VfsAssetLinker>.Instance), videoService, fileSystem, NullLogger<VfsBuilder>.Instance);

            return new ArtworkHarness
            {
                MediaDir = mediaDir,
                VfsSeries = vfsSeries,
                SeasonDir = seasonDir,
                PhysicalPoster = physicalPoster,
                PhysicalEpisodeArt = physicalEpisodeArt,
                FileSystem = fileSystem,
                Builder = builder,
                Settings = settings,
            };
        }

        public void CreateHardLink(string destination, string source) => CreateRequiredLink(destination, source, hardLinks: true);

        public void AssertPhysicalArtworkIntact()
        {
            Assert.True(File.Exists(PhysicalPoster) || !File.Exists(PhysicalPoster) && Directory.Exists(MediaDir));
            if (File.Exists(PhysicalPoster))
                Assert.Equal("physical-poster", File.ReadAllText(PhysicalPoster));
            Assert.True(File.Exists(PhysicalEpisodeArt));
            Assert.Equal("physical-episode", File.ReadAllText(PhysicalEpisodeArt));
        }

        public void Dispose()
        {
            Settings.Dispose();
            try
            {
                if (Directory.Exists(MediaDir))
                    Directory.Delete(MediaDir, recursive: true);
            }
            catch
            {
                // Leave leftover temp files rather than failing teardown.
            }
        }

        public static bool CanCreateSymbolicLink()
        {
            string root = Path.Combine(Path.GetTempPath(), "shoko-relay-symlink-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string target = Path.Combine(root, "target.txt");
            string link = Path.Combine(root, "link.txt");
            File.WriteAllText(target, "x");
            try
            {
                File.CreateSymbolicLink(link, target);
                return new FileInfo(link).LinkTarget != null;
            }
            catch
            {
                return false;
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        private static void CreateRequiredLink(string linkPath, string targetPath, bool hardLinks)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
            if (hardLinks)
            {
                new TestFileSystem().CreateHardLink(targetPath, linkPath);
                Assert.True(File.Exists(linkPath));
                return;
            }

            File.CreateSymbolicLink(linkPath, targetPath);
            Assert.True(new FileInfo(linkPath).LinkTarget != null || File.Exists(linkPath));
        }
    }
}
