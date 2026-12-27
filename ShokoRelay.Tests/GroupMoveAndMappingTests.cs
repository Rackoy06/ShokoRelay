using ShokoRelay.Helpers;
using Xunit;

namespace ShokoRelay.Tests;

public class GroupMoveAndMappingTests
{
    [Fact]
    public void BuildMappings_MapsEligibleGroups_AndSkipsNestedOrOverlappingGroups()
    {
        var result = GroupMappingHelper.BuildMappings([new(10, 10, 20, 20, [10, 20, 30]), new(11, 10, 10, 10, [10, 20]), new(12, 12, 40, 40, [40]), new(13, 13, 30, 30, [30, 50])]);

        Assert.Single(result.Maps);
        Assert.Equal(10, result.Maps[0].GroupId);
        Assert.Equal(20, result.Maps[0].PrimarySeriesId);
        Assert.Equal([10, 20, 30], result.Maps[0].MemberIds);
        Assert.Equal(2, result.Maps[0].SeasonBySeriesId[20]);
        Assert.Contains(result.Warnings, warning => warning.Contains("group 13", StringComparison.Ordinal) && warning.Contains("30", StringComparison.Ordinal));
    }

    [Fact]
    public void NestedMove_SameParent_RebuildsTopLevelMembersWithoutUnrelatedSeries()
    {
        var live = CreateNestedLookup();
        var cached = new Dictionary<int, IReadOnlyList<int>> { [100] = [1, 2, 3] };

        var affected = GroupMappingHelper.CollectSeriesMoveAffectedSeriesIds(2, oldGroupId: 110, newGroupId: 120, live, cached);

        Assert.Equal(100, GroupMappingHelper.ResolveTopLevelGroupId(110, live));
        Assert.Equal(100, GroupMappingHelper.ResolveTopLevelGroupId(120, live));
        Assert.Contains(1, affected);
        Assert.Contains(2, affected);
        Assert.Contains(3, affected);
        Assert.DoesNotContain(99, affected);
    }

    [Fact]
    public void NestedMove_DifferentParents_RebuildsBothTopLevelGroups()
    {
        var live = CreateNestedLookup();
        live[200] = new(200, 200, [4, 5]);
        live[210] = new(210, 200, [4]);
        var cached = new Dictionary<int, IReadOnlyList<int>> { [100] = [1, 2, 3], [200] = [4, 5] };

        var affected = GroupMappingHelper.CollectSeriesMoveAffectedSeriesIds(2, oldGroupId: 110, newGroupId: 210, live, cached);

        Assert.Contains(1, affected);
        Assert.Contains(2, affected);
        Assert.Contains(3, affected);
        Assert.Contains(4, affected);
        Assert.Contains(5, affected);
    }

    [Fact]
    public void NestedMove_ToUngrouped_KeepsOldTopLevelSiblings()
    {
        var live = CreateNestedLookup();
        var cached = new Dictionary<int, IReadOnlyList<int>> { [100] = [1, 2, 3] };

        var affected = GroupMappingHelper.CollectSeriesMoveAffectedSeriesIds(2, oldGroupId: 110, newGroupId: 0, live, cached);

        Assert.Contains(1, affected);
        Assert.Contains(2, affected);
        Assert.Contains(3, affected);
    }

    [Fact]
    public void NestedMove_FromUngrouped_RebuildsNewTopLevelGroup()
    {
        var live = CreateNestedLookup();
        var cached = new Dictionary<int, IReadOnlyList<int>>();

        var affected = GroupMappingHelper.CollectSeriesMoveAffectedSeriesIds(2, oldGroupId: 0, newGroupId: 120, live, cached);

        Assert.Contains(1, affected);
        Assert.Contains(2, affected);
        Assert.Contains(3, affected);
    }

    [Fact]
    public void NestedMove_MissingGroupReferences_StillRebuildsCachedAndMovedSeries()
    {
        var live = new Dictionary<int, GroupMappingHelper.GroupLookup>();
        var cached = new Dictionary<int, IReadOnlyList<int>> { [100] = [1, 2, 3] };

        var affected = GroupMappingHelper.CollectSeriesMoveAffectedSeriesIds(2, oldGroupId: 110, newGroupId: 999, live, cached);

        Assert.Contains(1, affected);
        Assert.Contains(2, affected);
        Assert.Contains(3, affected);
        Assert.Equal(110, GroupMappingHelper.ResolveTopLevelGroupId(110, live));
        Assert.Equal(999, GroupMappingHelper.ResolveTopLevelGroupId(999, live));
    }

    [Fact]
    public void NestedMove_MissingOldNestedGroup_RebuildsPreviousTopLevelMembers()
    {
        var live = new Dictionary<int, GroupMappingHelper.GroupLookup>();
        var cached = new Dictionary<int, IReadOnlyList<int>> { [100] = [1, 2, 3] };

        var affected = GroupMappingHelper.CollectSeriesMoveAffectedSeriesIds(2, oldGroupId: 110, newGroupId: 0, live, cached);

        Assert.Contains(1, affected);
        Assert.Contains(2, affected);
        Assert.Contains(3, affected);
        Assert.DoesNotContain(99, affected);
    }

    private static Dictionary<int, GroupMappingHelper.GroupLookup> CreateNestedLookup() =>
        new()
        {
            [100] = new(100, 100, [1, 2, 3]),
            [110] = new(110, 100, [1, 2]),
            [120] = new(120, 100, [3]),
        };
}
