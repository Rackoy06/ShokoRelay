using Microsoft.Extensions.Logging.Abstractions;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Video.Services;
using ShokoRelay.AnimeThemes;
using ShokoRelay.Config;
using ShokoRelay.Vfs;
using Xunit;

namespace ShokoRelay.Tests;

[Collection("RelayStaticState")]
public class ProductionVfsDeletionSafetyTests
{
    [SkippableFact]
    public async Task AnimeThemesCleanup_PreservesUserCreatedSymlinkIntoThemeTree()
    {
        Skip.IfNot(CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var harness = ThemeHarness.Create(hardLinks: false);
        string userLink = Path.Combine(harness.ShortsDir, "user-theme.webm");
        File.CreateSymbolicLink(userLink, harness.ThemeFile);

        await harness.Mapping.ApplyMappingAsync([42]);

        Assert.True(new FileInfo(userLink).LinkTarget != null);
        Assert.True(File.Exists(harness.ThemeFile));
        Assert.Equal("theme-bytes", File.ReadAllText(harness.ThemeFile));
    }

    [Fact]
    public async Task AnimeThemesCleanup_PreservesUserCreatedHardLinkMatchingThemeIdentity()
    {
        using var harness = ThemeHarness.Create(hardLinks: true);
        string userLink = Path.Combine(harness.ShortsDir, "user-theme.webm");
        harness.FileSystem.CreateHardLink(harness.ThemeFile, userLink);
        Assert.Equal(harness.FileSystem.GetFileStat(harness.ThemeFile)!.Identity, harness.FileSystem.GetFileStat(userLink)!.Identity);

        await harness.Mapping.ApplyMappingAsync([42]);

        Assert.True(File.Exists(userLink));
        Assert.Equal("theme-bytes", File.ReadAllText(userLink));
        Assert.True(File.Exists(harness.ThemeFile));
    }

    [Fact]
    public async Task AnimeThemesCleanup_RemovesRecordedOwnedThemeLink()
    {
        using var harness = ThemeHarness.Create(hardLinks: true);
        string stale = Path.Combine(harness.ShortsDir, "stale-theme.webm");
        harness.FileSystem.CreateHardLink(harness.ThemeFile, stale);
        VfsArtworkOwnership.Record(harness.VfsSeries, stale, harness.ThemeFile, harness.FileSystem);

        await harness.Mapping.ApplyMappingAsync([42]);

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(harness.ThemeFile));
    }

    private static bool CanCreateSymbolicLink()
    {
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-theme-symlink-" + Guid.NewGuid().ToString("N"));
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

    private sealed class ThemeHarness : IDisposable
    {
        public required string MediaDir { get; init; }
        public required string VfsSeries { get; init; }
        public required string ShortsDir { get; init; }
        public required string ThemeFile { get; init; }
        public required TestFileSystem FileSystem { get; init; }
        public required AnimeThemesMapping Mapping { get; init; }
        public required RelayTestSettings Settings { get; init; }
        public required ConfigProvider Config { get; init; }

        public static ThemeHarness Create(bool hardLinks)
        {
            var settings = new RelayTestSettings(config =>
            {
                config.Advanced.VfsGenerationMode = hardLinks ? VfsGenerationMode.HardLinks : VfsGenerationMode.SymbolicLinks;
                config.Advanced.UseShokoGroupStructure = false;
            });

            string mediaDir = Path.Combine(Path.GetTempPath(), "shoko-relay-theme-" + Guid.NewGuid().ToString("N"));
            string vfsSeries = Path.Combine(mediaDir, "!ShokoRelayVFS", "42");
            string shortsDir = Path.Combine(vfsSeries, "Shorts");
            string themeDir = Path.Combine(mediaDir, "!AnimeThemes");
            Directory.CreateDirectory(shortsDir);
            Directory.CreateDirectory(themeDir);
            File.WriteAllText(Path.Combine(mediaDir, "!ShokoRelayVFS", ".ignore"), string.Empty);

            string video = Path.Combine(mediaDir, "Show - 01.mkv");
            string themeFile = Path.Combine(themeDir, "theme.webm");
            File.WriteAllText(video, "video");
            File.WriteAllText(themeFile, "theme-bytes");

            var fileSystem = new TestFileSystem();
            var library = FakeShokoFactory.CreateSeriesWithPreferredImages(42, video, mediaDir, withPreferredImages: true);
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

            string configRoot = Path.Combine(mediaDir, "plugin-config");
            Directory.CreateDirectory(configRoot);
            var applicationPaths = InterfaceStub.Create<IApplicationPaths>(stub =>
            {
                stub.Values["ConfigurationsPath"] = configRoot;
                stub.Values["CachePath"] = Path.Combine(mediaDir, "plugin-cache");
                stub.Values["ThemesPath"] = Path.Combine(mediaDir, "themes");
            });
            var config = new ConfigProvider(applicationPaths);
            File.WriteAllText(Path.Combine(config.ConfigDirectory, "anidb_animethemes_xrefs.csv"), "# filepath,video_id,anidb_id\n");

            var mapping = new AnimeThemesMapping(null!, new HttpClient(), metadata, videoService, fileSystem, config, NullLogger<AnimeThemesMapping>.Instance);

            return new ThemeHarness
            {
                MediaDir = mediaDir,
                VfsSeries = vfsSeries,
                ShortsDir = shortsDir,
                ThemeFile = themeFile,
                FileSystem = fileSystem,
                Mapping = mapping,
                Settings = settings,
                Config = config,
            };
        }

        public void Dispose()
        {
            Config.Dispose();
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
    }
}
