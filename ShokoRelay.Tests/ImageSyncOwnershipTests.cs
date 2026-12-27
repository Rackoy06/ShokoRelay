using ShokoRelay.Services;
using Xunit;

namespace ShokoRelay.Tests;

public class ImageSyncOwnershipTests
{
    [Fact]
    public void MappedMember_SeasonArtwork_SurvivesSecondaryAndRepeatedSync()
    {
        var store = new FakeImageStore();
        store.SetPreferred("series:20", ImageSlot.SeriesPrimary, "member-original-poster");

        RunMappedSeasonUpload(store, memberSeriesId: 20, seasonPoster: "season-02-poster");
        Assert.Equal("member-original-poster", store.GetPreferred("series:20", ImageSlot.SeriesPrimary));
        Assert.Equal("season-02-poster", store.GetPreferred("season:20", ImageSlot.SeasonPrimary));

        RunSecondaryPass(store, seriesId: 20, primaryId: 10, mappedMember: true);
        Assert.Equal("member-original-poster", store.GetPreferred("series:20", ImageSlot.SeriesPrimary));
        Assert.Equal("season-02-poster", store.GetPreferred("season:20", ImageSlot.SeasonPrimary));

        RunMappedSeasonUpload(store, memberSeriesId: 20, seasonPoster: "season-02-poster");
        RunSecondaryPass(store, seriesId: 20, primaryId: 10, mappedMember: true);
        Assert.Equal("member-original-poster", store.GetPreferred("series:20", ImageSlot.SeriesPrimary));
        Assert.Equal("season-02-poster", store.GetPreferred("season:20", ImageSlot.SeasonPrimary));
    }

    [Fact]
    public void MappedMember_DoesNotStoreSeasonPosterOnSeriesPrimary()
    {
        Assert.True(ImageSyncPolicy.MappedSeasonPosterUsesSeasonEntity());
        var role = ImageSyncPolicy.ClassifySeries(20, 10, isMappedGroupMember: true);
        Assert.Equal(ImageSyncPolicy.SeriesImageRole.MappedGroupMember, role);
        Assert.False(ImageSyncPolicy.ShouldSyncSeriesArtwork(role));
        Assert.False(ImageSyncPolicy.ShouldPurgeSecondarySeriesArtwork(role));
    }

    [Fact]
    public void TmdbSecondary_StillPurgesRelaySeriesArtwork()
    {
        var store = new FakeImageStore();
        store.SetPreferred("series:30", ImageSlot.SeriesPrimary, "relay-series-poster");
        RunSecondaryPass(store, seriesId: 30, primaryId: 10, mappedMember: false);
        Assert.Null(store.GetPreferred("series:30", ImageSlot.SeriesPrimary));
    }

    [Fact]
    public void MisplacedSeasonPoster_IsDetachedOnlyWhenItIsNotTheSeriesPoster()
    {
        Assert.True(ImageSyncPolicy.ShouldDetachMisplacedSeasonPoster(true, true, matchesSeasonPosterHash: true, matchesSeriesPosterHash: false));
        Assert.False(ImageSyncPolicy.ShouldDetachMisplacedSeasonPoster(true, true, matchesSeasonPosterHash: true, matchesSeriesPosterHash: true));
        Assert.False(ImageSyncPolicy.ShouldDetachMisplacedSeasonPoster(false, true, matchesSeasonPosterHash: true, matchesSeriesPosterHash: false));
    }

    private static void RunMappedSeasonUpload(FakeImageStore store, int memberSeriesId, string seasonPoster)
    {
        store.SetPreferred($"season:{memberSeriesId}", ImageSlot.SeasonPrimary, seasonPoster);
        string? seriesPrimary = store.GetPreferred($"series:{memberSeriesId}", ImageSlot.SeriesPrimary);
        if (ImageSyncPolicy.ShouldDetachMisplacedSeasonPoster(true, seriesPrimary == seasonPoster, seriesPrimary == seasonPoster, seriesPrimary != seasonPoster && seriesPrimary != null))
            store.Clear($"series:{memberSeriesId}", ImageSlot.SeriesPrimary);
    }

    private static void RunSecondaryPass(FakeImageStore store, int seriesId, int primaryId, bool mappedMember)
    {
        var role = ImageSyncPolicy.ClassifySeries(seriesId, primaryId, mappedMember);
        if (ImageSyncPolicy.ShouldPurgeSecondarySeriesArtwork(role))
            store.Clear($"series:{seriesId}", ImageSlot.SeriesPrimary);
    }

    private enum ImageSlot
    {
        SeriesPrimary,
        SeasonPrimary,
    }

    private sealed class FakeImageStore
    {
        private readonly Dictionary<(string Entity, ImageSlot Slot), string> _images = [];

        public void SetPreferred(string entity, ImageSlot slot, string image) => _images[(entity, slot)] = image;

        public string? GetPreferred(string entity, ImageSlot slot) => _images.TryGetValue((entity, slot), out var image) ? image : null;

        public void Clear(string entity, ImageSlot slot) => _images.Remove((entity, slot));
    }
}
