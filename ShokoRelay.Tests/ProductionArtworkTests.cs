using Microsoft.Extensions.Logging.Abstractions;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Video.Services;
using ShokoRelay.Config;
using ShokoRelay.Helpers;
using ShokoRelay.Vfs;
using Xunit;

namespace ShokoRelay.Tests;

[Collection("RelayStaticState")]
public class ProductionArtworkTests
{
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefreshSeriesArtworkLinks_RemovesRenamedHardLinksAndSymlinks_WithoutTouchingPhysicalArtwork(bool useHardLinks)
    {
        Skip.If(!useHardLinks && !CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var settings = new RelayTestSettings(config =>
        {
            config.Advanced.VfsGenerationMode = useHardLinks ? VfsGenerationMode.HardLinks : VfsGenerationMode.SymbolicLinks;
            config.Advanced.UseShokoGroupStructure = false;
        });

        string mediaDir = Path.Combine(Path.GetTempPath(), "shoko-relay-refresh-" + Guid.NewGuid().ToString("N"));
        string vfsSeries = Path.Combine(mediaDir, "!ShokoRelayVFS", "42");
        string seasonDir = Path.Combine(vfsSeries, "Season 1");
        Directory.CreateDirectory(mediaDir);
        Directory.CreateDirectory(seasonDir);

        string video = Path.Combine(mediaDir, "Show - 01.mkv");
        string physicalPoster = Path.Combine(mediaDir, "poster.jpg");
        string physicalEpisodeArt = Path.Combine(mediaDir, "Show - 01.jpg");
        string userFile = Path.Combine(vfsSeries, "cover.jpg");
        string seriesNfo = Path.Combine(mediaDir, "tvshow.nfo");
        string episodeSub = Path.Combine(mediaDir, "Show - 01.srt");
        File.WriteAllText(video, "video");
        File.WriteAllText(physicalPoster, "physical-poster");
        File.WriteAllText(physicalEpisodeArt, "physical-episode");
        File.WriteAllText(userFile, "user-cover");
        File.WriteAllText(seriesNfo, "nfo");
        File.WriteAllText(episodeSub, "subtitle");

        string vfsSeasonPoster = Path.Combine(vfsSeries, "Season01.jpg");
        string vfsEpisodeArt = Path.Combine(seasonDir, "S01E01 [7].jpg");
        string vfsVideo = Path.Combine(seasonDir, "S01E01 [7].mkv");
        CreateRequiredLink(vfsSeasonPoster, physicalPoster, useHardLinks);
        CreateRequiredLink(vfsEpisodeArt, physicalEpisodeArt, useHardLinks);
        CreateRequiredLink(vfsVideo, video, useHardLinks);
        var fileSystem = new TestFileSystem();
        VfsArtworkOwnership.Record(vfsSeries, vfsSeasonPoster, physicalPoster, fileSystem);
        VfsArtworkOwnership.Record(vfsSeries, vfsEpisodeArt, physicalEpisodeArt, fileSystem);

        var library = FakeShokoFactory.CreateSeriesWithPreferredImages(42, video, mediaDir);
        var builder = CreateBuilder(library.Metadata, fileSystem);

        int changed = builder.RefreshSeriesArtworkLinks(42);

        Assert.True(changed >= 0);
        Assert.False(File.Exists(vfsSeasonPoster));
        Assert.False(File.Exists(vfsEpisodeArt));
        Assert.True(File.Exists(physicalPoster));
        Assert.True(File.Exists(physicalEpisodeArt));
        Assert.Equal("physical-poster", File.ReadAllText(physicalPoster));
        Assert.Equal("physical-episode", File.ReadAllText(physicalEpisodeArt));
        Assert.True(File.Exists(userFile));
        Assert.Equal("user-cover", File.ReadAllText(userFile));
        Assert.True(File.Exists(vfsVideo));
        Assert.False(File.Exists(Path.Combine(vfsSeries, "tvshow.nfo")));
        Assert.False(File.Exists(Path.Combine(seasonDir, "S01E01 [7].srt")));
        Directory.Delete(mediaDir, recursive: true);
    }

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefreshSeriesArtworkLinks_RelinksLocalFallback_WhenNoRemoteImageRemains(bool useHardLinks)
    {
        Skip.If(!useHardLinks && !CanCreateSymbolicLink(), "Symbolic links are not supported in this environment.");

        using var settings = new RelayTestSettings(config =>
        {
            config.Advanced.VfsGenerationMode = useHardLinks ? VfsGenerationMode.HardLinks : VfsGenerationMode.SymbolicLinks;
            config.Advanced.UseShokoGroupStructure = false;
            config.TmdbThumbnails = false;
        });

        string mediaDir = Path.Combine(Path.GetTempPath(), "shoko-relay-fallback-" + Guid.NewGuid().ToString("N"));
        string vfsSeries = Path.Combine(mediaDir, "!ShokoRelayVFS", "42");
        string seasonDir = Path.Combine(vfsSeries, "Season 1");
        Directory.CreateDirectory(mediaDir);
        Directory.CreateDirectory(seasonDir);

        string video = Path.Combine(mediaDir, "Show - 01.mkv");
        string physicalPoster = Path.Combine(mediaDir, "poster.jpg");
        string physicalEpisodeArt = Path.Combine(mediaDir, "Show - 01.jpg");
        File.WriteAllText(video, "video");
        File.WriteAllText(physicalPoster, "physical-poster");
        File.WriteAllText(physicalEpisodeArt, "physical-episode");
        CreateRequiredLink(Path.Combine(seasonDir, "S01E01 [7].mkv"), video, useHardLinks);

        var fileSystem = new TestFileSystem();
        var library = FakeShokoFactory.CreateSeriesWithPreferredImages(42, video, mediaDir, withPreferredImages: false);
        var builder = CreateBuilder(library.Metadata, fileSystem);

        builder.RefreshSeriesArtworkLinks(42);

        Assert.True(File.Exists(Path.Combine(vfsSeries, "poster.jpg")));
        Assert.True(File.Exists(Path.Combine(seasonDir, "S01E01 [7].jpg")));
        Assert.Equal("physical-poster", File.ReadAllText(physicalPoster));
        Assert.Equal("physical-episode", File.ReadAllText(physicalEpisodeArt));
        Directory.Delete(mediaDir, recursive: true);
    }

    [Fact]
    public void RefreshSeriesArtworkLinks_UsesMovieFolder_WithoutTouchingUnrelatedShows()
    {
        using var settings = new RelayTestSettings(config =>
        {
            config.Advanced.VfsGenerationMode = VfsGenerationMode.HardLinks;
            config.Advanced.MovieGenerationMode = MovieGenerationMode.EnabledRemove;
            config.Advanced.UseShokoGroupStructure = false;
            config.Advanced.TmdbEpNumbering = false;
            config.Advanced.MergeTmdbSeries = false;
        });

        string mediaDir = Path.Combine(Path.GetTempPath(), "shoko-relay-movie-art-" + Guid.NewGuid().ToString("N"));
        string movieFolder = Path.Combine(mediaDir, "!ShokoRelayMovieVFS", "7");
        string tvFolder = Path.Combine(mediaDir, "!ShokoRelayVFS", "42");
        string otherFolder = Path.Combine(mediaDir, "!ShokoRelayVFS", "99");
        Directory.CreateDirectory(mediaDir);
        Directory.CreateDirectory(movieFolder);
        Directory.CreateDirectory(tvFolder);
        Directory.CreateDirectory(otherFolder);

        string video = Path.Combine(mediaDir, "Movie.mkv");
        string physicalPoster = Path.Combine(mediaDir, "poster.jpg");
        File.WriteAllText(video, "video");
        File.WriteAllText(physicalPoster, "physical-poster");
        CreateRequiredLink(Path.Combine(movieFolder, "Movie [7].mkv"), video, useHardLinks: true);
        string staleMoviePoster = Path.Combine(movieFolder, "Season01.jpg");
        string otherPoster = Path.Combine(otherFolder, "poster.jpg");
        CreateRequiredLink(staleMoviePoster, physicalPoster, useHardLinks: true);
        File.WriteAllText(otherPoster, "other-show");
        var fileSystem = new TestFileSystem();
        VfsArtworkOwnership.Record(movieFolder, staleMoviePoster, physicalPoster, fileSystem);

        var library = FakeShokoFactory.CreateSeriesWithPreferredImages(42, video, mediaDir, seriesType: AnimeType.Movie);
        var builder = CreateBuilder(library.Metadata, fileSystem);

        builder.RefreshSeriesArtworkLinks(42);

        Assert.False(File.Exists(staleMoviePoster));
        Assert.True(File.Exists(otherPoster));
        Assert.Equal("other-show", File.ReadAllText(otherPoster));
        Assert.True(File.Exists(physicalPoster));
        Assert.False(File.Exists(Path.Combine(tvFolder, "poster.jpg")));
        Directory.Delete(mediaDir, recursive: true);
    }

    [Fact]
    public void ArtworkFolderSelection_DoesNotFallBackToAnUnrelatedFolder()
    {
        string movieFolder = Path.Combine("lib", "!ShokoRelayMovieVFS", "99");
        string tvFolder = Path.Combine("lib", "!ShokoRelayVFS", "42");
        string[] paths = [movieFolder, tvFolder];
        Assert.Equal(tvFolder, VfsArtworkFolders.ResolveTvFolder(paths, 42, "!ShokoRelayVFS"));
        Assert.Equal(movieFolder, VfsArtworkFolders.ResolveMovieFolder(paths, "99", "!ShokoRelayMovieVFS"));
        Assert.Null(VfsArtworkFolders.ResolveMappingFolder([movieFolder], 42, "99", "!ShokoRelayVFS", "!ShokoRelayMovieVFS", preferMovieFolder: false));
        Assert.Equal(movieFolder, VfsArtworkFolders.ResolveMappingFolder(paths, 42, "99", "!ShokoRelayVFS", "!ShokoRelayMovieVFS", preferMovieFolder: true));
    }

    [Fact]
    public void LocalArtworkClassification_DoesNotTreatCoverJpgAsAPoster()
    {
        Assert.Equal(LocalArtworkPolicy.ArtworkKind.NotArtwork, LocalArtworkPolicy.Classify("cover.jpg"));
        Assert.Equal(LocalArtworkPolicy.ArtworkKind.Poster, LocalArtworkPolicy.Classify("poster.jpg"));
        Assert.Null(LocalArtworkPolicy.ToImageType(LocalArtworkPolicy.ArtworkKind.NotArtwork));
    }

    private static VfsBuilder CreateBuilder(Shoko.Abstractions.Metadata.Services.IMetadataService metadata, TestFileSystem fileSystem) =>
        new(
            metadata,
            new VfsAssetLinker(InterfaceStub.Create<IVideoService>(), fileSystem, NullLogger<VfsAssetLinker>.Instance),
            InterfaceStub.Create<IVideoService>(),
            fileSystem,
            NullLogger<VfsBuilder>.Instance
        );

    private static void CreateRequiredLink(string linkPath, string targetPath, bool useHardLinks)
    {
        if (useHardLinks)
        {
            new TestFileSystem().CreateHardLink(targetPath, linkPath);
            Assert.True(File.Exists(linkPath));
            return;
        }

        File.CreateSymbolicLink(linkPath, targetPath);
        Assert.True(new FileInfo(linkPath).LinkTarget != null || File.Exists(linkPath));
    }

    private static bool CanCreateSymbolicLink()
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
}
