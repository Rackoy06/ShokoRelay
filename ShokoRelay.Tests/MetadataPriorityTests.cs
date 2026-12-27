using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using ShokoRelay.Helpers;
using ShokoRelay.Services;
using ShokoRelay.Vfs;
using Xunit;

namespace ShokoRelay.Tests;

[Collection("RelayStaticState")]
public class MetadataPriorityTests
{
    [Fact]
    public void PreferredShokoPoster_BeatsLocalPoster()
    {
        Assert.Equal(MetadataPriority.SourceRank.PreferredShoko, MetadataPriority.RankImage(true, true, true, true));
        Assert.False(MetadataPriority.ShouldExposeLocalArtwork(true, true, true));
        Assert.False(LocalArtworkPolicy.ShouldExpose(LocalArtworkPolicy.ArtworkKind.Poster, hasUsableRemoteImage: true));
    }

    [Fact]
    public void PreferredShokoTitle_BeatsLanguageMatchedTmdbTitle()
    {
        Assert.Equal("Shoko Preferred", MetadataPriority.SelectText("Shoko Preferred", "English Shoko Title", "TMDB English Title"));
        Assert.Equal(MetadataPriority.SourceRank.PreferredShoko, MetadataPriority.RankText("Shoko Preferred", "English Shoko Title", "TMDB English Title"));
    }

    [Fact]
    public void PreferredOverview_BeatsExternalOverview()
    {
        Assert.Equal("Preferred overview", MetadataPriority.SelectText("Preferred overview", "Other Shoko overview", "TMDB overview"));
    }

    [Fact]
    public void PreferredBackdropAndLogo_BeatLocalAlternatives()
    {
        Assert.False(LocalArtworkPolicy.ShouldExpose(LocalArtworkPolicy.ArtworkKind.Backdrop, true));
        Assert.False(LocalArtworkPolicy.ShouldExpose(LocalArtworkPolicy.ArtworkKind.Logo, true));
        Assert.Equal(LocalArtworkPolicy.ArtworkKind.Backdrop, LocalArtworkPolicy.Classify("fanart.jpg"));
        Assert.Equal(LocalArtworkPolicy.ArtworkKind.Logo, LocalArtworkPolicy.Classify("clearlogo.png"));
    }

    [Fact]
    public void OtherShokoData_IsUsedWhenNoPreferredValueExists()
    {
        Assert.Equal("Other Shoko title", MetadataPriority.SelectText(null, "Other Shoko title", "TMDB title"));
        Assert.Equal(MetadataPriority.SourceRank.OtherShoko, MetadataPriority.RankImage(false, true, true, true));
        Assert.False(MetadataPriority.ShouldExposeLocalArtwork(false, true, false));
    }

    [Fact]
    public void Tmdb_IsUsedOnlyWhenShokoHasNoUsableValue()
    {
        Assert.Equal("TMDB title", MetadataPriority.SelectText(" ", "", "TMDB title"));
        Assert.Equal(MetadataPriority.SourceRank.External, MetadataPriority.RankImage(false, false, true, true));
        Assert.False(MetadataPriority.ShouldExposeLocalArtwork(false, false, true));
    }

    [Fact]
    public void LocalArtwork_IsExposedOnlyWhenShokoHasNoUsableImage()
    {
        Assert.True(MetadataPriority.ShouldExposeLocalArtwork(false, false, false));
        Assert.True(LocalArtworkPolicy.ShouldExpose(LocalArtworkPolicy.ArtworkKind.Poster, false));
        Assert.Equal(LocalArtworkPolicy.ArtworkKind.Poster, LocalArtworkPolicy.Classify("poster.jpg"));
        Assert.Equal(LocalArtworkPolicy.ArtworkKind.Poster, LocalArtworkPolicy.Classify("folder.png"));
        Assert.Equal(LocalArtworkPolicy.ArtworkKind.Poster, LocalArtworkPolicy.Classify("show.webp"));
    }

    [Fact]
    public void PreferredEpisodeTitles_CannotBeReplacedByTmdbGrouping()
    {
        Assert.True(MetadataPriority.IsExplicitPreferredEpisodeTitle("The Chosen Title", sourceIsUser: true, TextPreference.None, isDefaultEnumeration: false));
        Assert.False(MetadataPriority.CanExternalTitleReplaceEpisodeTitle("The Chosen Title", true, TextPreference.Overall, false));
        Assert.True(MetadataPriority.CanExternalTitleReplaceEpisodeTitle("Episode 1", false, TextPreference.Language, true));
    }

    [Fact]
    public void PreferredSeasonArtworkAndTitles_TakePriorityWhereAvailable()
    {
        Assert.Equal("Season Preferred", MetadataPriority.SelectText("Season Preferred", "Season 1", "TMDB Season"));
        Assert.Equal(LocalArtworkPolicy.ArtworkKind.SeasonPoster, LocalArtworkPolicy.Classify("Season02.jpg"));
        Assert.False(LocalArtworkPolicy.ShouldExpose(LocalArtworkPolicy.ArtworkKind.SeasonPoster, true));
    }

    [Fact]
    public void ImageSync_PreservesExistingPreferredArtwork()
    {
        Assert.False(ImageSyncPolicy.ShouldPreferUploadedImage(hasExistingPreferredImage: true, overwritePreferred: false));
        Assert.True(ImageSyncPolicy.CanUploadNonPreferredAlternative());
    }

    [Fact]
    public void ImageSync_LocalArtworkCannotSilentlyBecomePreferred()
    {
        Assert.False(ImageSyncPolicy.ShouldPreferUploadedImage(true, false));
        using var settings = new RelayTestSettings();
        Assert.False(global::ShokoRelay.ShokoRelay.Settings.Advanced.ImageSyncPreferLocalArtwork);
    }

    [Fact]
    public void ImageSync_ExplicitOverwriteBehaviourWorks()
    {
        Assert.True(ImageSyncPolicy.ShouldPreferUploadedImage(true, true));
        Assert.True(ImageSyncPolicy.ShouldPreferUploadedImage(false, false));
    }

    [Fact]
    public void ImageSync_RelayOwnedImagesDoNotCausePreferenceLoops()
    {
        Assert.True(ImageSyncPolicy.IsRelayOwnedSource(MetadataSource.User, MetadataSource.User, MetadataSource.AniDB));
        Assert.False(MetadataUpdatePolicy.ShouldIgnoreRelayImageWrite(MetadataSource.AniDB, MetadataSource.User, MetadataSource.AniDB, imageSyncWriteInProgress: false));
        Assert.True(
            MetadataUpdatePolicy.ShouldIgnoreRelayImageWrite(
                MetadataSource.AniDB,
                MetadataSource.User,
                MetadataSource.AniDB,
                imageSyncWriteInProgress: false,
                matchesRecordedWrite: true,
                preferredStateMatchesRecordedWrite: true
            )
        );
        Assert.False(MetadataUpdatePolicy.ShouldIgnoreRelayImageWrite(MetadataSource.TMDB, MetadataSource.User, MetadataSource.AniDB, imageSyncWriteInProgress: true));
    }

    [Fact]
    public void ImageChanges_InvalidateTheCorrectCacheKind()
    {
        Assert.Equal(MetadataUpdatePolicy.UpdateKind.ImageOnly, MetadataUpdatePolicy.ClassifyReason(UpdateReason.ImageUpdated));
        Assert.True(MetadataUpdatePolicy.RefreshesArtworkLinks(MetadataUpdatePolicy.UpdateKind.ImageOnly));
        Assert.False(MetadataUpdatePolicy.RebuildsMediaLinks(MetadataUpdatePolicy.UpdateKind.ImageOnly));
    }

    [Fact]
    public void PreferredTitleChanges_InvalidateTheCorrectCacheKind()
    {
        Assert.Equal(MetadataUpdatePolicy.UpdateKind.TitleOnly, MetadataUpdatePolicy.ClassifyTextChange(true));
        Assert.Equal(MetadataUpdatePolicy.UpdateKind.TitleOnly, MetadataUpdatePolicy.ClassifyReason(UpdateReason.Updated));
        Assert.False(MetadataUpdatePolicy.RebuildsMediaLinks(MetadataUpdatePolicy.UpdateKind.TitleOnly));
        Assert.False(MetadataUpdatePolicy.RefreshesArtworkLinks(MetadataUpdatePolicy.UpdateKind.TitleOnly));
    }

    [Fact]
    public void RepeatedEvents_AreDebounced()
    {
        long first = MetadataUpdatePolicy.NextDebounceReadyAt(1000, null, 1500, firstQueuedMs: 1000);
        long second = MetadataUpdatePolicy.NextDebounceReadyAt(1200, first, 1500, firstQueuedMs: 1000);
        Assert.Equal(2500, first);
        Assert.Equal(2700, second);
        Assert.Equal(MetadataUpdatePolicy.UpdateKind.ImageOnly, MetadataUpdatePolicy.Merge(MetadataUpdatePolicy.UpdateKind.TitleOnly, MetadataUpdatePolicy.UpdateKind.ImageOnly));
    }

    [Fact]
    public void OnlyAffectedItems_UseTargetedRefreshKinds()
    {
        Assert.False(MetadataUpdatePolicy.RebuildsMediaLinks(MetadataUpdatePolicy.UpdateKind.TitleOnly));
        Assert.False(MetadataUpdatePolicy.RebuildsMediaLinks(MetadataUpdatePolicy.UpdateKind.ImageOnly));
        Assert.True(MetadataUpdatePolicy.RebuildsMediaLinks(MetadataUpdatePolicy.UpdateKind.Structure));
    }

    [Fact]
    public void TitleOnlyUpdates_DoNotRebuildVfsMediaLinks()
    {
        Assert.False(MetadataUpdatePolicy.RebuildsMediaLinks(MetadataUpdatePolicy.ClassifyReason(UpdateReason.Updated)));
        Assert.False(MetadataUpdatePolicy.RebuildsMediaLinks(MetadataUpdatePolicy.ClassifyTextChange(true)));
    }

    [Fact]
    public void OrdinaryAnime_WorksWithGroupsDisabled()
    {
        using var settings = new RelayTestSettings(config => config.Advanced.UseShokoGroupStructure = false);
        GroupMappingHelper.InstallTestCache(false, GroupMappingHelper.BuildMappings([new(10, 10, 1, 1, [1, 2])]).Maps);
        Assert.False(GroupMappingHelper.IsMappedSeriesId(1));
        Assert.Equal("Standalone Preferred", MetadataPriority.SelectText("Standalone Preferred", "Language Title", "TMDB Title"));
    }

    [Fact]
    public void MappedGroups_UseTheSamePriorityRules()
    {
        using var settings = new RelayTestSettings(config => config.Advanced.UseShokoGroupStructure = true);
        var titles = TextHelper.ResolveMappedShowTitlesFromValues(true, "Custom Group Title", "Default Group Title", ("Main Preferred", "Main Preferred", "Alt"));
        Assert.Equal("Custom Group Title", titles.DisplayTitle);
        Assert.Equal("Main Preferred", MetadataPriority.SelectText("Main Preferred", "Language Title", "TMDB Title"));
    }

    [Fact]
    public void GroupSpecificPreferredMetadata_RemainsRespected()
    {
        using var settings = new RelayTestSettings(config => config.CollectionTitleLanguage = "en");
        Assert.Equal("Custom Group Title", TextHelper.ResolveMappedShowTitlesFromValues(true, "Custom Group Title", "Default", ("Main", "Main", null)).DisplayTitle);
        Assert.Equal(("Main", "Main", null), TextHelper.ResolveMappedShowTitlesFromValues(false, "Ignored", "Ignored", ("Main", "Main", null)));
    }

    [Fact]
    public void ExistingGroupsMappingAndSeasonBehaviour_RemainIntact()
    {
        var mapped = GroupMappingHelper.BuildMappings([new(10, 10, 20, 20, [10, 20, 30])]).Maps;
        Assert.Single(mapped);
        Assert.Equal(1, mapped[0].SeasonBySeriesId[10]);
        Assert.Equal(2, mapped[0].SeasonBySeriesId[20]);
        Assert.Equal(3, mapped[0].SeasonBySeriesId[30]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VfsArtworkDecisions_WorkInSymlinkAndHardLinkModes(bool useHardLinks)
    {
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-art-" + Guid.NewGuid().ToString("N"));
        string mediaDir = Path.Combine(root, "media");
        string vfsRoot = Path.Combine(root, "!ShokoRelayVFS");
        string vfsSeries = Path.Combine(vfsRoot, "42");
        Directory.CreateDirectory(mediaDir);
        Directory.CreateDirectory(vfsSeries);
        string physicalPoster = Path.Combine(mediaDir, "poster.jpg");
        File.WriteAllText(physicalPoster, "physical-poster");
        string vfsPoster = Path.Combine(vfsSeries, "poster.jpg");

        CreateArtworkLink(vfsPoster, physicalPoster, useHardLinks);
        Assert.True(LocalArtworkPolicy.IsGeneratedVfsArtworkPath(vfsPoster, vfsRoot));
        Assert.False(LocalArtworkPolicy.ShouldExpose(LocalArtworkPolicy.ArtworkKind.Poster, hasUsableRemoteImage: true));

        File.Delete(vfsPoster);
        Assert.True(File.Exists(physicalPoster));
        Assert.Equal("physical-poster", File.ReadAllText(physicalPoster));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void PhysicalArtwork_SurvivesVfsRebuildCleanup()
    {
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-art-rebuild-" + Guid.NewGuid().ToString("N"));
        string vfsRoot = Path.Combine(root, "!ShokoRelayVFS");
        string seriesFolder = Path.Combine(vfsRoot, "7");
        string mediaRoot = Path.Combine(root, "media");
        string physicalPoster = Path.Combine(mediaRoot, "poster.jpg");
        Directory.CreateDirectory(seriesFolder);
        Directory.CreateDirectory(mediaRoot);
        File.WriteAllText(physicalPoster, "keep-me");
        CreateArtworkLink(Path.Combine(seriesFolder, "poster.jpg"), physicalPoster, useHardLinks: false);

        VfsSafeDelete.DeleteDirectoryTree(seriesFolder);

        Assert.True(File.Exists(physicalPoster));
        Assert.Equal("keep-me", File.ReadAllText(physicalPoster));
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void NoPlatformSpecificPaths_AreHardcodedInArtworkPolicy()
    {
        string source = File.ReadAllText(Path.Combine(FindRepoRoot(), "ShokoRelay", "Helpers", "LocalArtworkPolicy.cs"));
        Assert.DoesNotContain("/mnt/", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TrueNAS", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"C:\Users\", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("G:\\", source, StringComparison.OrdinalIgnoreCase);
    }

    private static void CreateArtworkLink(string linkPath, string targetPath, bool useHardLinks)
    {
        if (useHardLinks)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /H \"{linkPath}\" \"{targetPath}\"") { CreateNoWindow = true, UseShellExecute = false };
                    using var process = System.Diagnostics.Process.Start(start);
                    process?.WaitForExit();
                    if (process?.ExitCode == 0 && File.Exists(linkPath))
                        return;
                }
                else
                {
                    var start = new System.Diagnostics.ProcessStartInfo("ln") { CreateNoWindow = true, UseShellExecute = false };
                    start.ArgumentList.Add(targetPath);
                    start.ArgumentList.Add(linkPath);
                    using var process = System.Diagnostics.Process.Start(start);
                    process?.WaitForExit();
                    if (process?.ExitCode == 0 && File.Exists(linkPath))
                        return;
                }
            }
            catch
            {
                // Fall through to a copy when the current filesystem cannot create hard links.
            }

            File.Copy(targetPath, linkPath);
            return;
        }

        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            File.Copy(targetPath, linkPath);
        }
    }

    private static string FindRepoRoot()
    {
        string? current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "ShokoRelay.slnx")))
                return current;
            current = Directory.GetParent(current)?.FullName;
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
    }
}
