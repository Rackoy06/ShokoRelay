using ShokoRelay.Helpers;
using ShokoRelay.Vfs;
using Xunit;

namespace ShokoRelay.Tests;

public class OverrideAndVfsSafetyTests
{
    [Fact]
    public void MixedOverrideLine_ReportsGroupingAndCoordinateConflictsIndependently()
    {
        var warnings = OverrideHelper.CollectMappedGroupOverrideWarningsFromResolved(
            4,
            [100, 200],
            [(100, 10), (200, 20)],
            [],
            hasCoordinates: true,
            localId => localId is 10 or 20 or 30 ? [10, 20, 30] : null,
            localId => localId is 10 or 20 or 30 ? 20 : null,
            localId => localId is 10 or 20 or 30
        );

        Assert.Contains(warnings, warning => warning.Contains("conflicts with mapped Shoko group 20", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("Coordinate overrides for AniDB ID 100", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("Coordinate overrides for AniDB ID 200", StringComparison.Ordinal));
    }

    [Fact]
    public void PartialResolution_StillReportsConflictsAmongResolvedIds()
    {
        var warnings = OverrideHelper.CollectMappedGroupOverrideWarningsFromResolved(
            7,
            [100, 200, 999],
            [(100, 10), (200, 20)],
            [999],
            hasCoordinates: false,
            localId => localId is 10 or 20 or 30 ? [10, 20, 30] : null,
            _ => 20,
            localId => localId is 10 or 20 or 30
        );

        Assert.Contains(warnings, warning => warning.Contains("Validation was incomplete", StringComparison.Ordinal) && warning.Contains("999", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Contains("conflicts with mapped Shoko group", StringComparison.Ordinal));
    }

    [Fact]
    public void UnresolvedIds_AreReportedWithoutInventingAConflict()
    {
        var warnings = OverrideHelper.CollectMappedGroupOverrideWarningsFromResolved(8, [901, 902], [], [901, 902], hasCoordinates: true, _ => [10, 20], _ => 10, _ => true);

        Assert.Contains(warnings, warning => warning.Contains("Validation was incomplete", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, warning => warning.Contains("conflicts with mapped Shoko group", StringComparison.Ordinal));
    }

    [Fact]
    public void ChoosePrimarySeriesId_PreservesDisabledAndConflictPrecedence()
    {
        Assert.Equal(10, OverrideHelper.ChoosePrimarySeriesId(10, mergeSeries: false, enforceTmdbNumbering: true, 20, false, 30, 40));
        Assert.Equal(20, OverrideHelper.ChoosePrimarySeriesId(10, true, true, 20, false, 30, 40));
        Assert.Equal(30, OverrideHelper.ChoosePrimarySeriesId(10, true, true, 20, true, 30, 40));
        Assert.Equal(40, OverrideHelper.ChoosePrimarySeriesId(10, true, true, null, false, null, 40));
        Assert.True(OverrideHelper.ShouldIgnoreMappedGroupCoordinates(true, true));
        Assert.False(OverrideHelper.ShouldIgnoreMappedGroupCoordinates(false, true));
    }

    [Fact]
    public void MergedMappings_KeepEarliestGroupSeason_AndPresentSeasonsOmitEmpties()
    {
        var indexes = MapHelper.SelectMergedMappingIndexes([(7, null, false, 3, 1), (7, null, false, 1, 4), (8, null, false, 2, 1)], mappedGroup: true);
        Assert.Equal([1, 2], indexes);
        Assert.Equal([1, 2], MapHelper.CollectPresentSeasons([2, 1, 2]));
    }

    [Fact]
    public void SafeDelete_RemovesVfsTreeWithoutDeletingLinkedMedia()
    {
        string root = Path.Combine(Path.GetTempPath(), "shoko-relay-vfs-test-" + Guid.NewGuid().ToString("N"));
        string vfsRoot = Path.Combine(root, "!ShokoRelayVFS");
        string seriesFolder = Path.Combine(vfsRoot, "42");
        string mediaRoot = Path.Combine(root, "media");
        string mediaFile = Path.Combine(mediaRoot, "episode.mkv");
        Directory.CreateDirectory(seriesFolder);
        Directory.CreateDirectory(mediaRoot);
        File.WriteAllText(mediaFile, "original-media");
        File.WriteAllText(Path.Combine(seriesFolder, "local.nfo"), "vfs");

        string linkPath = Path.Combine(seriesFolder, "S01E01.mkv");
        CreateDirectoryOrFileLink(linkPath, mediaFile, directory: false);
        string dirLinkPath = Path.Combine(seriesFolder, "Season 1");
        CreateDirectoryOrFileLink(dirLinkPath, mediaRoot, directory: true);

        Assert.True(VfsSafeDelete.IsManagedVfsFolder(seriesFolder, vfsRoot, 42));
        Assert.False(VfsSafeDelete.IsManagedVfsFolder(mediaRoot, vfsRoot, 42));

        VfsSafeDelete.DeleteDirectoryTree(seriesFolder);

        Assert.False(Directory.Exists(seriesFolder));
        Assert.True(File.Exists(mediaFile));
        Assert.Equal("original-media", File.ReadAllText(mediaFile));
        Directory.Delete(root, recursive: true);
    }

    private static void CreateDirectoryOrFileLink(string linkPath, string targetPath, bool directory)
    {
        try
        {
            if (directory)
                Directory.CreateSymbolicLink(linkPath, targetPath);
            else
                File.CreateSymbolicLink(linkPath, targetPath);
            return;
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            if (!directory)
            {
                File.Copy(targetPath, linkPath);
                return;
            }

            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linkPath}\" \"{targetPath}\"") { CreateNoWindow = true, UseShellExecute = false };
            using var process = System.Diagnostics.Process.Start(start);
            process?.WaitForExit();
            if (process?.ExitCode == 0)
                return;
        }

        throw new InvalidOperationException($"Unable to create a test link at '{linkPath}'.");
    }
}
