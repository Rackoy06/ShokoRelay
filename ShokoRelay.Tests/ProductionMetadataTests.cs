using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Shoko;
using ShokoRelay.Helpers;
using ShokoRelay.Plex;
using ShokoRelay.Vfs;
using Xunit;

namespace ShokoRelay.Tests;

[Collection("RelayStaticState")]
public class ProductionMetadataTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolvePublishedEpisodeImage_PublishesPreferredShokoThumb_RegardlessOfTmdbThumbnails(bool tmdbThumbnails)
    {
        using var settings = new RelayTestSettings(config => config.TmdbThumbnails = tmdbThumbnails);
        var episode = new FakeImageEntity();
        var preferred = new FakeImage(1, MetadataSource.Shoko, preferred: true) { Type = ImageEntityType.Backdrop };
        var tmdb = new FakeImage(2, MetadataSource.TMDB, preferred: false) { Type = ImageEntityType.Backdrop };
        episode.CrossReferences.Add(new FakeCrossReference(1, episode, preferred, MetadataSource.Shoko, ImageEntityType.Backdrop, preferred: true));
        episode.CrossReferences.Add(new FakeCrossReference(2, episode, tmdb, MetadataSource.TMDB, ImageEntityType.Backdrop, preferred: false));

        var published = MetadataPriority.ResolvePublishedEpisodeImage(episode, null, tmdbThumbnails, "SHOKO");
        Assert.Same(preferred, published);
        Assert.True(MetadataPriority.CanPublishEpisodeThumb(episode, null, tmdbThumbnails, "SHOKO"));
    }

    [Fact]
    public void ResolvePublishedEpisodeImage_KeepsLocalFallback_WhenNoRemoteImageAndTmdbThumbnailsDisabled()
    {
        using var settings = new RelayTestSettings(config => config.TmdbThumbnails = false);
        var episode = new FakeImageEntity();
        Assert.Null(MetadataPriority.ResolvePublishedEpisodeImage(episode, null, tmdbThumbnailsEnabled: false, "SHOKO"));
        Assert.False(MetadataPriority.CanPublishEpisodeThumb(episode, null, tmdbThumbnailsEnabled: false, "SHOKO"));
    }

    [Fact]
    public void ResolvePublishedEpisodeImage_UsesTmdbOnlyWhenEnabledAndShokoHasNoEpisodeImage()
    {
        var episode = new FakeImageEntity();
        var tmdbEpisode = new FakeImageEntity();
        var tmdb = new FakeImage(3, MetadataSource.TMDB, preferred: true) { Type = ImageEntityType.Backdrop };
        tmdbEpisode.CrossReferences.Add(new FakeCrossReference(3, tmdbEpisode, tmdb, MetadataSource.TMDB, ImageEntityType.Backdrop, preferred: true));

        Assert.Null(MetadataPriority.ResolvePublishedEpisodeImage(episode, tmdbEpisode, tmdbThumbnailsEnabled: false, "SHOKO"));
        Assert.Same(tmdb, MetadataPriority.ResolvePublishedEpisodeImage(episode, tmdbEpisode, tmdbThumbnailsEnabled: true, "SHOKO"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MapEpisodeImages_PublishesPreferredShokoThumb_RegardlessOfTmdbThumbnails(bool tmdbThumbnails)
    {
        using var settings = new RelayTestSettings(config => config.TmdbThumbnails = tmdbThumbnails);
        string mediaDir = Path.Combine(Path.GetTempPath(), "shoko-relay-episode-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(mediaDir);
        string video = Path.Combine(mediaDir, "Show - 01.mkv");
        File.WriteAllText(video, "video");
        var library = FakeShokoFactory.CreateSeriesWithPreferredImages(42, video, mediaDir);
        var mapper = new PlexMetadata(library.Metadata, null!, null!, new TestFileSystem());
        var context = new PlexMetadata.SeriesContext(library.Series, null, null, ("Show", "Show", null), "", false, MapHelper.GetSeriesFileData(library.Series, library.Metadata), null);

        object[] images = mapper.MapEpisodeImages(library.Episode, context);
        string preferredId = library.Episode.GetPreferredImageForType(ImageEntityType.Backdrop)!.ID.ToString();

        Assert.Contains(images, image => image is ImageInfo info && info.Url.Contains(preferredId, StringComparison.OrdinalIgnoreCase));
        Directory.Delete(mediaDir, recursive: true);
    }

    [Fact]
    public void MapMovieImages_KeepsPreferredShokoPoster_ForMultiPartMovies()
    {
        using var settings = new RelayTestSettings();
        string mediaDir = Path.Combine(Path.GetTempPath(), "shoko-relay-movie-meta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(mediaDir);
        string video = Path.Combine(mediaDir, "Movie.mkv");
        File.WriteAllText(video, "video");
        var library = FakeShokoFactory.CreateSeriesWithPreferredImages(42, video, mediaDir, seriesType: AnimeType.Movie);
        ((InterfaceStub)(object)library.Episode).Values["EpisodeNumber"] = 2;
        var mapper = new PlexMetadata(library.Metadata, null!, null!, new TestFileSystem());
        var context = new PlexMetadata.SeriesContext(library.Series, null, null, ("Movie", "Movie", null), "", false, MapHelper.GetSeriesFileData(library.Series, library.Metadata), null);

        object[] images = mapper.MapMovieImages(library.Episode, context);
        string preferredId = library.Series.GetPreferredImageForType(ImageEntityType.Primary)!.ID.ToString();

        Assert.Contains(images, image => image is ImageInfo info && info.Type == "coverPoster" && info.Url.Contains(preferredId, StringComparison.OrdinalIgnoreCase));
        Directory.Delete(mediaDir, recursive: true);
    }

    [Fact]
    public void ResolveGroupShokoImage_UsesNonPreferredGroupImageBeforeSeriesFallback()
    {
        var group = new FakeImageEntity();
        var other = new FakeImage(4, MetadataSource.Shoko, preferred: false);
        group.CrossReferences.Add(new FakeCrossReference(4, group, other, MetadataSource.Shoko, ImageEntityType.Primary, preferred: false));
        Assert.Same(other, MetadataPriority.ResolveGroupShokoImage(group, ImageEntityType.Primary));
        Assert.Null(MetadataPriority.GetPreferredImage(group, ImageEntityType.Primary));
    }

    [Fact]
    public void Debounce_HonoursMaximumWaitAndKeepsTheFinalKind()
    {
        long first = MetadataUpdatePolicy.NextDebounceReadyAt(1000, null, 1500, firstQueuedMs: 1000, maxDebounceMs: 4000);
        long later = MetadataUpdatePolicy.NextDebounceReadyAt(4500, first, 1500, firstQueuedMs: 1000, maxDebounceMs: 4000);
        Assert.Equal(2500, first);
        Assert.Equal(5000, later);
        Assert.Equal(MetadataUpdatePolicy.UpdateKind.ImageOnly, MetadataUpdatePolicy.Merge(MetadataUpdatePolicy.UpdateKind.TitleOnly, MetadataUpdatePolicy.UpdateKind.ImageOnly));
    }

    [Fact]
    public void GroupTitleUpdate_DoesNotQueueAMediaRebuild_WhenMembershipIsUnchanged()
    {
        using var settings = new RelayTestSettings(config => config.Advanced.UseShokoGroupStructure = true);
        GroupMappingHelper.InstallTestCache(true, GroupMappingHelper.BuildMappings([new(10, 10, 1, 1, [1, 2])]).Maps);

        var series1 = InterfaceStub.Create<IShokoSeries>(stub => stub.Values["LocalID"] = 1);
        var series2 = InterfaceStub.Create<IShokoSeries>(stub => stub.Values["LocalID"] = 2);
        var group = InterfaceStub.Create<IShokoGroup>(stub =>
        {
            stub.Values["LocalID"] = 10;
            stub.Values["TopLevelGroupID"] = 10;
            stub.Values["MainSeriesID"] = 1;
            stub.Values["AllSeries"] = new[] { series1, series2 };
        });
        var metadata = InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IMetadataService>(stub =>
        {
            stub.Values["GetShokoGroupByID"] = new Func<object?[]?, object?>(_ => group);
            stub.Values["GetShokoSeriesByID"] = new Func<object?[]?, object?>(args =>
                args?[0] is 1 ? series1
                : args?[0] is 2 ? series2
                : null
            );
        });
        var plexMetadata = new PlexMetadata(metadata, null!, null!, new TestFileSystem());
        var watcher = CreateWatcher(metadata, plexMetadata);

        watcher.HandleGroupUpdated(new GroupInfoUpdatedEventArgs(group, UpdateReason.Updated));

        Assert.Empty(watcher.PendingRebuildSeriesIds);
        Assert.NotEmpty(watcher.PendingMetadataSeriesIds);
    }

    [Fact]
    public void GroupMembershipChange_StillQueuesAMediaRebuild()
    {
        using var settings = new RelayTestSettings(config => config.Advanced.UseShokoGroupStructure = true);
        GroupMappingHelper.InstallTestCache(true, GroupMappingHelper.BuildMappings([new(10, 10, 1, 1, [1, 2])]).Maps);

        var series1 = InterfaceStub.Create<IShokoSeries>(stub => stub.Values["LocalID"] = 1);
        var series2 = InterfaceStub.Create<IShokoSeries>(stub => stub.Values["LocalID"] = 2);
        var series3 = InterfaceStub.Create<IShokoSeries>(stub => stub.Values["LocalID"] = 3);
        var group = InterfaceStub.Create<IShokoGroup>(stub =>
        {
            stub.Values["LocalID"] = 10;
            stub.Values["TopLevelGroupID"] = 10;
            stub.Values["MainSeriesID"] = 1;
            stub.Values["AllSeries"] = new[] { series1, series2, series3 };
        });
        var metadata = InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IMetadataService>(stub =>
        {
            stub.Values["GetShokoGroupByID"] = new Func<object?[]?, object?>(_ => group);
            stub.Values["GetShokoSeriesByID"] = new Func<object?[]?, object?>(args =>
                args?[0] is 1 ? series1
                : args?[0] is 2 ? series2
                : args?[0] is 3 ? series3
                : null
            );
        });
        var plexMetadata = new PlexMetadata(metadata, null!, null!, new TestFileSystem());
        var watcher = CreateWatcher(metadata, plexMetadata);

        watcher.HandleGroupUpdated(new GroupInfoUpdatedEventArgs(group, UpdateReason.Updated));

        Assert.NotEmpty(watcher.PendingRebuildSeriesIds);
    }

    [Fact]
    public void Stop_ClearsPendingMetadataUpdates()
    {
        using var settings = new RelayTestSettings();
        var metadata = InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IMetadataService>();
        var plexMetadata = new PlexMetadata(metadata, null!, null!, new TestFileSystem());
        var watcher = CreateWatcher(metadata, plexMetadata);
        watcher.Start();
        watcher.QueueMetadataUpdateForTest([42], MetadataUpdatePolicy.UpdateKind.TitleOnly);
        Assert.Contains(42, watcher.PendingMetadataSeriesIds);
        watcher.Stop();
        Assert.Empty(watcher.PendingMetadataSeriesIds);
    }

    private static VfsWatcher CreateWatcher(Shoko.Abstractions.Metadata.Services.IMetadataService metadata, PlexMetadata plexMetadata) =>
        new(
            InterfaceStub.Create<Shoko.Abstractions.Video.Services.IVideoService>(),
            InterfaceStub.Create<Shoko.Abstractions.Video.Services.IVideoReleaseService>(),
            null!,
            metadata,
            InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IMetadataLinkingService>(),
            InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IMetadataOrderingService>(),
            InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IShokoGroupManager>(),
            null!,
            null!,
            null!,
            null!,
            null!,
            plexMetadata,
            new TestFileSystem(),
            InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IImageManager>(),
            InterfaceStub.Create<Shoko.Abstractions.Metadata.Services.IMetadataTextManager>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<VfsWatcher>.Instance
        );
}
