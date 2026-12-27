using ShokoRelay.Vfs;
using Xunit;

namespace ShokoRelay.Tests;

[Collection("RelayStaticState")]
public class VfsDirectoryCreationTests
{
    [Fact]
    public void TryCreateNewDirectory_CreatesMissingDirectoryExclusively()
    {
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-mkdir-" + Guid.NewGuid().ToString("N"));
        string created = Path.Combine(root, "exclusive");
        Directory.CreateDirectory(root);

        try
        {
            Assert.True(VfsSafeDelete.TryCreateNewDirectory(created));
            Assert.True(Directory.Exists(created));
            Assert.False(VfsSafeDelete.TryCreateNewDirectory(created));
            Assert.True(Directory.Exists(created));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TryCreateNewDirectory_ReturnsFalseWhenDirectoryAlreadyExists()
    {
        string existing = Path.Combine(Path.GetTempPath(), "shoko-relay-mkdir-existing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(existing);

        try
        {
            Assert.False(VfsSafeDelete.TryCreateNewDirectory(existing));
            Assert.True(Directory.Exists(existing));
        }
        finally
        {
            Directory.Delete(existing, recursive: true);
        }
    }

    [Fact]
    public void CreateOwnedDirectory_RecordsExclusiveCreationAndIgnoresConcurrentExistingDirectory()
    {
        using var settings = new RelayTestSettings();
        string mediaDir = Path.Combine(Path.GetTempPath(), "shoko-relay-owned-dir-" + Guid.NewGuid().ToString("N"));
        string vfsSeries = Path.Combine(mediaDir, "!ShokoRelayVFS", "42");
        Directory.CreateDirectory(vfsSeries);
        var fileSystem = new TestFileSystem();

        try
        {
            string created = Path.Combine(vfsSeries, "RelayCreated");
            VfsArtworkOwnership.CreateOwnedDirectory(vfsSeries, created, fileSystem);
            Assert.True(Directory.Exists(created));
            Assert.True(VfsArtworkOwnership.IsOwnedDirectory(created, fileSystem));

            string concurrent = Path.Combine(vfsSeries, "ConcurrentUserDir");
            Directory.CreateDirectory(concurrent);
            VfsArtworkOwnership.CreateOwnedDirectory(vfsSeries, concurrent, fileSystem);
            Assert.True(Directory.Exists(concurrent));
            Assert.False(VfsArtworkOwnership.IsOwnedDirectory(concurrent, fileSystem));
            Assert.False(VfsArtworkOwnership.TryDeleteOwnedEmptyDirectory(concurrent, fileSystem));
            Assert.True(Directory.Exists(concurrent));
        }
        finally
        {
            try
            {
                if (Directory.Exists(mediaDir))
                    Directory.Delete(mediaDir, recursive: true);
            }
            catch
            {
                // Leave leftover temp files rather than failing teardown.
            }
        }
    }
}
