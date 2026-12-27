using ShokoRelay.Helpers;
using Xunit;

namespace ShokoRelay.Tests;

public class GroupMappingRulesTests
{
    [Fact]
    public void EligibleTopLevelGroup_RequiresMultipleDistinctMembers()
    {
        Assert.False(GroupMappingHelper.IsEligibleTopLevelGroup(10, 10, 0));
        Assert.False(GroupMappingHelper.IsEligibleTopLevelGroup(10, 10, 1));
        Assert.True(GroupMappingHelper.IsEligibleTopLevelGroup(10, 10, 2));
    }

    [Fact]
    public void NestedGroups_AreNotMappedIndependently()
    {
        Assert.False(GroupMappingHelper.IsEligibleTopLevelGroup(11, 10, 3));
    }

    [Fact]
    public void DistinctMemberIds_DropsDuplicatesAndInvalidIds_PreservingOrder()
    {
        Assert.Equal([4, 8, 15], GroupMappingHelper.DistinctMemberIds([4, 0, 8, 4, -1, 15, 8]));
    }

    [Fact]
    public void ResolvePrimarySeriesId_UsesMainSeriesWhenItBelongsToAllSeries()
    {
        Assert.Equal(20, GroupMappingHelper.ResolvePrimarySeriesId(20, 99, [10, 20, 30]));
    }

    [Fact]
    public void ResolvePrimarySeriesId_FallsBackToMainSeriesIdThenFirstAllSeriesMember()
    {
        Assert.Equal(30, GroupMappingHelper.ResolvePrimarySeriesId(null, 30, [10, 20, 30]));
        Assert.Equal(10, GroupMappingHelper.ResolvePrimarySeriesId(99, 98, [10, 20, 30]));
        Assert.Equal(0, GroupMappingHelper.ResolvePrimarySeriesId(1, 1, []));
    }

    [Fact]
    public void AssignSeasonNumbers_FollowsAllSeriesOrder_AndDoesNotMoveMainSeriesToSeasonOne()
    {
        var seasons = GroupMappingHelper.AssignSeasonNumbers([10, 20, 30]);
        Assert.Equal(1, seasons[10]);
        Assert.Equal(2, seasons[20]);
        Assert.Equal(3, seasons[30]);
        Assert.Equal(20, GroupMappingHelper.ResolvePrimarySeriesId(20, 20, [10, 20, 30]));
        Assert.Equal(2, seasons[20]);
    }

    [Fact]
    public void EmptyMembers_KeepStableSeasonNumbers_ButAreOmittedUntilFilesExist()
    {
        var seasons = GroupMappingHelper.AssignSeasonNumbers([10, 20, 30]);
        Assert.Equal([1, 3], GroupMappingHelper.GetPresentSeasonNumbers(seasons, new HashSet<int> { 10, 30 }));
        Assert.Equal([1, 2, 3], GroupMappingHelper.GetPresentSeasonNumbers(seasons, new HashSet<int> { 10, 20, 30 }));
        Assert.Equal(2, seasons[20]);
    }

    [Fact]
    public void SharedPhysicalFile_StaysInEarliestAllSeriesSeason()
    {
        var owner = GroupMappingHelper.SelectSharedFileOwner([(3, 1), (1, 4), (2, 1)]);
        Assert.Equal((1, 4), owner);
    }

    [Fact]
    public void ManualOverride_ConflictsWhenItWouldSplitOrReidentifyAMappedGroup()
    {
        Assert.True(GroupMappingHelper.ManualOverrideConflictsWithGroup([10, 20], 10, [10, 20, 30], 20));
        Assert.True(GroupMappingHelper.ManualOverrideConflictsWithGroup([10, 20, 30], 10, [10, 20, 30], 20));
        Assert.True(GroupMappingHelper.ManualOverrideConflictsWithGroup([10, 40], 10, [10, 20, 30], 10));
        Assert.False(GroupMappingHelper.ManualOverrideConflictsWithGroup([10, 20, 30], 20, [10, 20, 30], 20));
        Assert.False(GroupMappingHelper.ManualOverrideConflictsWithGroup([40, 50], 40, [10, 20, 30], 10));
    }

    [Fact]
    public void GroupsDisabled_SecondaryPrune_KeepsOriginalTmdbFilteredBehaviour()
    {
        Assert.Equal((false, false), GroupMappingHelper.GetSecondaryPrunePolicy(false, false, isCleanBuild: true, isFiltered: false, primaryKeepsMovieFolders: false));
        Assert.Equal((true, true), GroupMappingHelper.GetSecondaryPrunePolicy(false, false, isCleanBuild: false, isFiltered: true, primaryKeepsMovieFolders: false));
        Assert.Equal((true, false), GroupMappingHelper.GetSecondaryPrunePolicy(false, false, isCleanBuild: false, isFiltered: true, primaryKeepsMovieFolders: true));
        Assert.Equal((false, true), GroupMappingHelper.GetSecondaryPrunePolicy(false, false, isCleanBuild: false, isFiltered: false, primaryKeepsMovieFolders: false));
    }

    [Fact]
    public void GroupsEnabled_MappedSecondaryPrune_RunsOnIncrementalBuildsAndRemovesMovieFolders()
    {
        Assert.Equal((true, true), GroupMappingHelper.GetSecondaryPrunePolicy(true, true, isCleanBuild: false, isFiltered: true, primaryKeepsMovieFolders: false));
        Assert.Equal((true, true), GroupMappingHelper.GetSecondaryPrunePolicy(true, true, isCleanBuild: false, isFiltered: false, primaryKeepsMovieFolders: true));
        Assert.Equal((false, false), GroupMappingHelper.GetSecondaryPrunePolicy(true, true, isCleanBuild: true, isFiltered: false, primaryKeepsMovieFolders: false));
    }

    [Fact]
    public void GroupsEnabled_UnmappedTmdbMerge_KeepsOriginalPrunePolicy()
    {
        Assert.Equal((true, false), GroupMappingHelper.GetSecondaryPrunePolicy(true, false, isCleanBuild: false, isFiltered: true, primaryKeepsMovieFolders: true));
        Assert.Equal((false, true), GroupMappingHelper.GetSecondaryPrunePolicy(true, false, isCleanBuild: false, isFiltered: false, primaryKeepsMovieFolders: false));
    }
}
