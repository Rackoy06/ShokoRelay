using Microsoft.Extensions.Logging.Abstractions;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Image.CrossReferences;
using Shoko.Abstractions.Metadata.Services;
using ShokoRelay.Services;
using Xunit;

namespace ShokoRelay.Tests;

[Collection("RelayStaticState")]
public class ProductionImageSyncTests
{
    [Fact]
    public async Task ProcessLocalAssetAsync_PreservesPreferredRelayImage_WhenLocalFileChanges()
    {
        using var settings = new RelayTestSettings();
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string poster = Path.Combine(root, "poster.jpg");
        File.WriteAllText(poster, "original-poster");

        var entity = new FakeImageEntity();
        var store = new FakeImageManager(entity);
        var service = new ImageSyncService(null!, null!, store.Manager, new TestFileSystem(), NullLogger<ImageSyncService>.Instance);

        var first = await service.ProcessLocalAssetAsync(poster, entity, ImageEntityType.Primary, "poster", "Series", "upload", [], []);
        Assert.True(first.Uploaded);
        Assert.NotNull(MetadataPriorityPreferred(entity));
        int preferredId = entity.CrossReferences.Single(xref => xref.IsPreferred).ID;

        File.WriteAllText(poster, "changed-poster");
        var second = await service.ProcessLocalAssetAsync(poster, entity, ImageEntityType.Primary, "poster", "Series", "upload", [], []);

        Assert.True(second.Uploaded);
        Assert.Contains(entity.CrossReferences, xref => xref.ID == preferredId && xref.IsPreferred);
        Assert.NotNull(entity.GetPreferredImageForType(ImageEntityType.Primary));
        Assert.True(entity.CrossReferences.Count >= 2);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task ProcessLocalAssetAsync_UploadFailure_LeavesPreferredImageIntact()
    {
        using var settings = new RelayTestSettings();
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-sync-fail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string poster = Path.Combine(root, "poster.jpg");
        File.WriteAllText(poster, "original-poster");

        var entity = new FakeImageEntity();
        var store = new FakeImageManager(entity);
        var service = new ImageSyncService(null!, null!, store.Manager, new TestFileSystem(), NullLogger<ImageSyncService>.Instance);
        await service.ProcessLocalAssetAsync(poster, entity, ImageEntityType.Primary, "poster", "Series", "upload", [], []);
        int preferredId = entity.CrossReferences.Single(xref => xref.IsPreferred).ID;

        store.FailNextUpload = true;
        File.WriteAllText(poster, "changed-poster");
        var failed = await service.ProcessLocalAssetAsync(poster, entity, ImageEntityType.Primary, "poster", "Series", "upload", [], []);

        Assert.True(failed.Error);
        Assert.Contains(entity.CrossReferences, xref => xref.ID == preferredId && xref.IsPreferred);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task ProcessLocalAssetAsync_UploadsAlternative_WithoutDeletingExistingShokoPreferredImage()
    {
        using var settings = new RelayTestSettings();
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-sync-shoko-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string poster = Path.Combine(root, "poster.jpg");
        File.WriteAllText(poster, "local-poster");

        var entity = new FakeImageEntity();
        var shokoImage = new FakeImage(50, MetadataSource.Shoko, preferred: true);
        entity.CrossReferences.Add(new FakeCrossReference(50, entity, shokoImage, MetadataSource.Shoko, ImageEntityType.Primary, preferred: true));
        var store = new FakeImageManager(entity);
        var service = new ImageSyncService(null!, null!, store.Manager, new TestFileSystem(), NullLogger<ImageSyncService>.Instance);

        var result = await service.ProcessLocalAssetAsync(poster, entity, ImageEntityType.Primary, "poster", "Series", "upload", [], []);

        Assert.True(result.Uploaded);
        Assert.Contains(entity.CrossReferences, xref => xref.ID == 50 && xref.IsPreferred);
        Assert.Contains(entity.CrossReferences, xref => xref.Source == ServiceRegistration.RelaySource && !xref.IsPreferred);
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task UserPreferringRelayImage_IsNotSuppressedAfterUpload()
    {
        using var settings = new RelayTestSettings();
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-sync-event-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string poster = Path.Combine(root, "poster.jpg");
        File.WriteAllText(poster, "local-poster");

        var entity = new FakeImageEntity();
        var userImage = new FakeImage(99, MetadataSource.User, preferred: true);
        entity.CrossReferences.Add(new FakeCrossReference(99, entity, userImage, MetadataSource.User, ImageEntityType.Primary, preferred: true));
        var store = new FakeImageManager(entity);
        var service = new ImageSyncService(null!, null!, store.Manager, new TestFileSystem(), NullLogger<ImageSyncService>.Instance);

        await service.ProcessLocalAssetAsync(poster, entity, ImageEntityType.Primary, "poster", "Series", "upload", [], []);
        var relayXref = entity.CrossReferences.Single(xref => xref.Source == ServiceRegistration.RelaySource);
        Assert.True(service.ShouldSuppressImageEvent(relayXref));

        foreach (var xref in entity.CrossReferences)
            xref.IsPreferred = xref.ID == relayXref.ID;
        relayXref.IsPreferred = true;
        Assert.False(service.ShouldSuppressImageEvent(relayXref));
        Directory.Delete(root, recursive: true);
    }

    private static IImage? MetadataPriorityPreferred(FakeImageEntity entity) => entity.GetPreferredImageForType(ImageEntityType.Primary);
}

internal sealed class FakeImageManager
{
    private readonly FakeImageEntity _entity;
    private int _nextId = 10;

    public FakeImageManager(FakeImageEntity entity)
    {
        _entity = entity;
        Manager = InterfaceStub.Create<IImageManager>(stub =>
        {
            stub.Values["UploadImage"] = new Func<object?[]?, object?>(args => Upload(args));
            stub.Values["AddImageCrossReference"] = new Func<object?[]?, object?>(args => Add(args));
            stub.Values["SetPreferredImageForEntity"] = new Func<object?[]?, object?>(args => Prefer(args));
            stub.Values["RemoveImageCrossReference"] = new Func<object?[]?, object?>(args => Remove(args));
            stub.Values["GetImageByID"] = new Func<object?[]?, object?>(args => args?[0] is Guid id ? _entity.CrossReferences.Select(xref => xref.Image).FirstOrDefault(image => image.ID == id) : null);
            stub.Values["PurgeImage"] = new Func<object?[]?, object?>(_ => Task.FromResult(true));
        });
    }

    public IImageManager Manager { get; }

    public bool FailNextUpload { get; set; }

    private IImage Upload(object?[]? args)
    {
        if (FailNextUpload)
            throw new InvalidOperationException("upload failed");
        var source = args?.OfType<MetadataSource>().FirstOrDefault() ?? MetadataSource.User;
        return new FakeImage(_nextId++, source, preferred: false);
    }

    private IImageCrossReference Add(object?[]? args)
    {
        var image = (FakeImage)args![1]!;
        var data = (ImageCrossReferenceData)args[2]!;
        var xref = new FakeCrossReference(_nextId++, _entity, image, data.Source, data.ImageType, data.IsPreferred);
        _entity.CrossReferences.Add(xref);
        return xref;
    }

    private IImageCrossReference Prefer(object?[]? args)
    {
        var target = (IImageCrossReference)args![0]!;
        foreach (var xref in _entity.CrossReferences)
            xref.IsPreferred = xref.ID == target.ID;
        return target;
    }

    private bool Remove(object?[]? args)
    {
        if (args?[0] is FakeCrossReference fake)
            _entity.CrossReferences.Remove(fake);
        return true;
    }
}
