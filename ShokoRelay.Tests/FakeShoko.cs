using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Image.CrossReferences;
using Shoko.Abstractions.Metadata.Image.Options;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;

namespace ShokoRelay.Tests;

internal sealed class FakeImage : IImage
{
    public FakeImage(int localId, MetadataSource source, bool preferred)
    {
        LocalID = localId;
        ID = Guid.NewGuid();
        PrimaryID = ID;
        Source = source;
        IsPreferred = preferred;
        ResourceID = localId.ToString();
    }

    public Guid ID { get; }
    public Guid PrimaryID { get; }
    public IReadOnlyList<Guid> LinkedIDs => [];
    public int LocalID { get; }
    public string ResourceID { get; }
    public MetadataSource Source { get; }
    public IImageCrossReference CrossReference { get; set; } = null!;
    public ImageEntityType Type { get; set; } = ImageEntityType.Primary;
    public string ContentType => "image/jpeg";
    public bool IsEnabled => true;
    public bool IsDesired => true;
    public bool IsPreferred { get; set; }
    public bool IsLocked => false;
    public bool IsAvailable => true;
    public bool IsPrimaryAvailable => true;
    public byte DownloadAttempts => 0;
    public bool HasSize => false;
    public double? AspectRatio => null;
    public int? Width => null;
    public int? Height => null;
    public bool HasRating => false;
    public double? Rating => null;
    public int? RatingVotes => null;
    public string LanguageCode => "en";
    public string CountryCode => "";
    public TitleLanguage Language => TitleLanguage.English;
    public string LocalPath => "";
    public DateTime CreatedAt => DateTime.UtcNow;
    public DateTime LastUpdatedAt => DateTime.UtcNow;

    public IImage GetPrimaryImage() => this;

    public IReadOnlyList<IImage> GetLinkedImages(bool includeSelf = false) => includeSelf ? [this] : [];

    public Stream GetStream() => new MemoryStream();

    public IReadOnlyList<IImageCrossReference> GetCrossReferences(
        ImageEntityType? imageType = null,
        MetadataSource? xrefSource = null,
        MetadataSource? imageSource = null,
        MetadataEntityType? entityType = null,
        bool? isEnabled = null,
        bool? isDesired = null,
        bool? isPreferred = null,
        bool? isAvailable = null,
        bool includeLinked = false
    ) => CrossReference == null ? [] : [CrossReference];

    public bool Equals(IImage? other) => other?.ID == ID;
}

internal sealed class FakeCrossReference : IImageCrossReference
{
    public FakeCrossReference(int id, IWithImages entity, FakeImage image, MetadataSource source, ImageEntityType type, bool preferred)
    {
        ID = id;
        Entity = entity;
        Image = image;
        Source = source;
        ImageType = type;
        IsPreferred = preferred;
        image.CrossReference = this;
        image.IsPreferred = preferred;
    }

    public int ID { get; }
    public IWithImages Entity { get; }
    public FakeImage Image { get; }
    public MetadataSource Source { get; }
    public MetadataSource ImageSource => Image.Source;
    public ImageEntityType ImageType { get; }
    public bool IsPreferred { get; set; }
    public bool IsEnabled => true;
    public bool IsDesired => true;
    public bool IsAvailable => true;
    public bool IsPrimaryAvailable => true;
    public bool HasRating => false;
    public double? Rating => null;
    public int? RatingVotes => null;
    public int Ordering => 0;
    public Guid ImageID => Image.ID;
    public Guid PrimaryImageID { get; set; }
    public MetadataGuid EntityID => Entity is FakeImageEntity fake ? fake.ID : new(MetadataSource.Shoko, MetadataEntityType.Series, "0");
    public DateOnly? EntityReleasedAt => null;
    public int? EntityEpisodeNumber => null;
    public int? EntitySeasonNumber => null;

    public IWithImages GetEntity() => Entity;

    public IImage GetImage() => Image;

    public IImage GetPrimaryImage() => Image;

    public DateTime CreatedAt => DateTime.UtcNow;
    public DateTime LastUpdatedAt => DateTime.UtcNow;
}

internal sealed class FakeImageEntity : IWithImages
{
    public List<FakeCrossReference> CrossReferences { get; } = [];
    public MetadataGuid ID { get; set; } = new(MetadataSource.Shoko, MetadataEntityType.Series, "0");

    public IImageCrossReference? DefaultBackdropImageCrossReference => null;
    public IImageCrossReference? DefaultBannerImageCrossReference => null;
    public IImageCrossReference? DefaultDiscImageCrossReference => null;
    public IImageCrossReference? DefaultLogoImageCrossReference => null;
    public IImageCrossReference? DefaultPrimaryImageCrossReference => CrossReferences.FirstOrDefault(xref => xref.ImageType == ImageEntityType.Primary && xref.IsPreferred);

    public IImage? GetPreferredImageForType(ImageEntityType imageType) => CrossReferences.FirstOrDefault(xref => xref.ImageType == imageType && xref.IsPreferred)?.Image;

    public IImage? GetBestImageForType(ImageEntityType imageType, bool primaryImage = true) => GetPreferredImageForType(imageType) ?? CrossReferences.FirstOrDefault(xref => xref.ImageType == imageType)?.Image;

    public IImage? GetDefaultImageForType(ImageEntityType imageType, bool primaryImage = true) => GetBestImageForType(imageType, primaryImage);

    public IImageCrossReference? GetBestImageCrossReferenceForType(ImageEntityType imageType, bool primaryImage = true) =>
        CrossReferences.FirstOrDefault(xref => xref.ImageType == imageType && xref.IsPreferred) ?? CrossReferences.FirstOrDefault(xref => xref.ImageType == imageType);

    public IImageCrossReference? GetDefaultImageCrossReferenceForType(ImageEntityType imageType) => GetBestImageCrossReferenceForType(imageType);

    public IImageCrossReference? GetPreferredImageCrossReferenceForType(ImageEntityType imageType) => CrossReferences.FirstOrDefault(xref => xref.ImageType == imageType && xref.IsPreferred);

    public IEnumerable<IImageCrossReference> GetBestImageCrossReferences(bool primaryImage = true) => CrossReferences;

    public IEnumerable<IImageCrossReference> GetDefaultImageCrossReferences() => CrossReferences;

    public IEnumerable<IImage> GetBestImages(bool primaryImage = true) => CrossReferences.Select(xref => xref.Image);

    public IEnumerable<IImage> GetDefaultImages() => CrossReferences.Select(xref => xref.Image);

    public IReadOnlyList<IImageCrossReference> GetPreferredImageCrossReferences() => [.. CrossReferences.Where(xref => xref.IsPreferred)];

    public IReadOnlyList<IImage> GetPreferredImages() => [.. CrossReferences.Where(xref => xref.IsPreferred).Select(xref => xref.Image)];

    public IReadOnlyList<IImageCrossReference> GetImageCrossReferences(ImageCrossReferenceFilteringOptions? options = null) => [.. CrossReferences.Where(xref => Matches(xref, options))];

    public IReadOnlyList<IImage> GetImages(ImageFilteringOptions? options = null) => [.. CrossReferences.Where(xref => Matches(xref, options)).Select(xref => xref.Image)];

    private static bool Matches(FakeCrossReference xref, ImageCrossReferenceFilteringOptions? options) =>
        options == null || ((options.ImageType == null || options.ImageType == xref.ImageType) && (options.XrefSource == null || options.XrefSource == xref.Source));

    private static bool Matches(FakeCrossReference xref, ImageFilteringOptions? options) =>
        options == null
        || (
            (options.ImageType == null || options.ImageType == xref.ImageType)
            && (options.IsPreferred == null || options.IsPreferred == xref.IsPreferred)
            && (options.IsEnabled == null || options.IsEnabled == xref.IsEnabled)
            && (options.IsAvailable == null || options.IsAvailable == xref.IsAvailable)
        );
}

internal sealed class FakeMetadataService
{
    private readonly IShokoSeries _series;

    public FakeMetadataService(IShokoSeries series) => _series = series;

    public IMetadataService Service =>
        InterfaceStub.Create<IMetadataService>(stub =>
        {
            stub.Values["GetShokoSeriesByID"] = new Func<object?[]?, object?>(args => args?[0] is int id && id == _series.LocalID ? _series : null);
            stub.Values["GetShokoGroupByID"] = new Func<object?[]?, object?>(_ => null);
        });
}

internal static class FakeShokoFactory
{
    public static (IMetadataService Metadata, IShokoSeries Series, IShokoEpisode Episode) CreateSeriesWithPreferredImages(
        int seriesId,
        string videoPath,
        string mediaDir,
        bool withPreferredImages = true,
        AnimeType seriesType = AnimeType.TV
    )
    {
        var seriesImages = new FakeImageEntity();
        var episodeImages = new FakeImageEntity();
        var seriesPoster = new FakeImage(1, MetadataSource.Shoko, preferred: true);
        var episodeThumb = new FakeImage(2, MetadataSource.Shoko, preferred: true) { Type = ImageEntityType.Backdrop };
        var series = InterfaceStub.Create<IShokoSeries>();
        var episode = InterfaceStub.Create<IShokoEpisode>();
        var video = InterfaceStub.Create<IVideo>();
        var file = InterfaceStub.Create<IVideoFile>();
        var folder = InterfaceStub.Create<IManagedFolder>();
        var seriesStub = (InterfaceStub)(object)series;
        var episodeStub = (InterfaceStub)(object)episode;
        var videoStub = (InterfaceStub)(object)video;
        var fileStub = (InterfaceStub)(object)file;
        var folderStub = (InterfaceStub)(object)folder;

        if (withPreferredImages)
        {
            seriesImages.CrossReferences.Add(new FakeCrossReference(1, seriesImages, seriesPoster, MetadataSource.Shoko, ImageEntityType.Primary, preferred: true));
            episodeImages.CrossReferences.Add(new FakeCrossReference(2, episodeImages, episodeThumb, MetadataSource.Shoko, ImageEntityType.Backdrop, preferred: true));
        }

        folderStub.Values["Path"] = mediaDir;
        folderStub.Values["Name"] = "media";
        folderStub.Values["ID"] = 1;
        folderStub.Values["DropFolderType"] = DropFolderType.Destination;

        fileStub.Values["Path"] = videoPath;
        fileStub.Values["RelativePath"] = Path.GetFileName(videoPath);
        fileStub.Values["ManagedFolder"] = folder;

        videoStub.Values["LocalID"] = 7;
        videoStub.Values["ID"] = 7;
        videoStub.Values["IsIgnored"] = false;
        videoStub.Values["Files"] = new[] { file };
        videoStub.Values["FileName"] = Path.GetFileName(videoPath);

        episodeStub.Values["LocalID"] = 7;
        episodeStub.Values["ShokoSeriesID"] = seriesId;
        episodeStub.Values["ID"] = new MetadataGuid(MetadataSource.Shoko, MetadataEntityType.Episode, "7");
        episodeStub.Values["Type"] = EpisodeType.Episode;
        episodeStub.Values["IsHidden"] = false;
        episodeStub.Values["SeasonNumber"] = 1;
        episodeStub.Values["EpisodeNumber"] = 1;
        episodeStub.Values["Videos"] = new List<IVideo> { video };
        episodeStub.Values["Series"] = series;
        episodeStub.Values["GetImages"] = new Func<object?[]?, object?>(args => episodeImages.GetImages(args?[0] as ImageFilteringOptions));
        episodeStub.Values["GetPreferredImageForType"] = new Func<object?[]?, object?>(args => episodeImages.GetPreferredImageForType((ImageEntityType)args![0]!));
        episodeStub.Values["GetBestImageForType"] = new Func<object?[]?, object?>(args => episodeImages.GetBestImageForType((ImageEntityType)args![0]!));
        episodeStub.Values["GetImageCrossReferences"] = new Func<object?[]?, object?>(args => episodeImages.GetImageCrossReferences(args?[0] as ImageCrossReferenceFilteringOptions));
        episodeStub.Values["GetLinkedEpisodes"] = new Func<object?[]?, object?>(_ => Array.Empty<IEpisode>());
        episodeStub.Values["GetLinkedMovies"] = new Func<object?[]?, object?>(_ => Array.Empty<object>());

        seriesStub.Values["LocalID"] = seriesId;
        seriesStub.Values["AnidbAnimeID"] = seriesId;
        seriesStub.Values["ID"] = new MetadataGuid(MetadataSource.Shoko, MetadataEntityType.Series, seriesId.ToString());
        seriesStub.Values["Type"] = seriesType;
        seriesStub.Values["Episodes"] = new List<IShokoEpisode> { episode };
        seriesStub.Values["GetImages"] = new Func<object?[]?, object?>(args => seriesImages.GetImages(args?[0] as ImageFilteringOptions));
        seriesStub.Values["GetPreferredImageForType"] = new Func<object?[]?, object?>(args => seriesImages.GetPreferredImageForType((ImageEntityType)args![0]!));
        seriesStub.Values["GetBestImageForType"] = new Func<object?[]?, object?>(args => seriesImages.GetBestImageForType((ImageEntityType)args![0]!));
        seriesStub.Values["GetImageCrossReferences"] = new Func<object?[]?, object?>(args => seriesImages.GetImageCrossReferences(args?[0] as ImageCrossReferenceFilteringOptions));
        seriesStub.Values["GetLinkedMovies"] = new Func<object?[]?, object?>(_ => Array.Empty<object>());
        seriesStub.Values["GetLinkedSeries"] = new Func<object?[]?, object?>(_ => Array.Empty<object>());
        seriesStub.Values["PreferredTitle"] = null;

        var metadata = new FakeMetadataService(series).Service;
        return (metadata, series, episode);
    }
}
