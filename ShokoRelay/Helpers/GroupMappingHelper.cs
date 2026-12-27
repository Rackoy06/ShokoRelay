using ShokoRelay.Plex;

namespace ShokoRelay.Helpers;

/// <summary>Maps Shoko top-level groups onto a single Plex show whose seasons follow Shoko group order.</summary>
public static class GroupMappingHelper
{
    #region Data Models

    /// <summary>Resolved mapping for one multi-series Shoko group.</summary>
    /// <param name="GroupId">Top-level Shoko group ID.</param>
    /// <param name="PrimarySeriesId">Show identity series ID (group main series).</param>
    /// <param name="MemberIds">Member series IDs in Shoko <c>AllSeries</c> order.</param>
    /// <param name="SeasonBySeriesId">Plex season number assigned to each member series.</param>
    /// <param name="EpisodeNumberBySeriesId">Plex episode number assigned to each member episode inside that member's season.</param>
    private sealed record GroupMap(
        int GroupId,
        int PrimarySeriesId,
        IReadOnlyList<int> MemberIds,
        IReadOnlyDictionary<int, int> SeasonBySeriesId,
        IReadOnlyDictionary<int, IReadOnlyDictionary<int, int>> EpisodeNumberBySeriesId
    );

    /// <summary>Live or test snapshot of a Shoko group used to build mappings.</summary>
    /// <param name="GroupId">The Shoko group ID.</param>
    /// <param name="TopLevelGroupId">The group's top-level group ID.</param>
    /// <param name="MainSeriesLocalId">The resolved MainSeries local ID, if present.</param>
    /// <param name="MainSeriesId">The group's MainSeriesID fallback.</param>
    /// <param name="MemberIdsInAllSeriesOrder">Member series IDs in <c>AllSeries</c> order.</param>
    public sealed record GroupMappingCandidate(int GroupId, int TopLevelGroupId, int? MainSeriesLocalId, int MainSeriesId, IReadOnlyList<int> MemberIdsInAllSeriesOrder);

    /// <summary>A successfully mapped top-level group.</summary>
    /// <param name="GroupId">Top-level Shoko group ID.</param>
    /// <param name="PrimarySeriesId">Show identity series ID.</param>
    /// <param name="MemberIds">Distinct member series IDs in <c>AllSeries</c> order.</param>
    /// <param name="SeasonBySeriesId">Stable Plex season numbers keyed by member series ID.</param>
    public sealed record BuiltGroupMapping(int GroupId, int PrimarySeriesId, IReadOnlyList<int> MemberIds, IReadOnlyDictionary<int, int> SeasonBySeriesId);

    /// <summary>The result of applying eligibility, identity, and overlap rules to a set of groups.</summary>
    /// <param name="Maps">Successfully mapped groups, in processing order.</param>
    /// <param name="Warnings">Overlap or skip warnings collected while mapping.</param>
    public sealed record GroupMappingBuildResult(IReadOnlyList<BuiltGroupMapping> Maps, IReadOnlyList<string> Warnings);

    /// <summary>Lookup data for a live Shoko group, including nested groups.</summary>
    /// <param name="GroupId">The Shoko group ID.</param>
    /// <param name="TopLevelGroupId">The group's top-level group ID.</param>
    /// <param name="AllSeriesIds">Series IDs currently returned by the group's <c>AllSeries</c>.</param>
    public sealed record GroupLookup(int GroupId, int TopLevelGroupId, IReadOnlyList<int> AllSeriesIds);

    #endregion

    #region Cache

    /// <summary>Cached group maps keyed by member Shoko series ID.</summary>
    private static volatile IReadOnlyDictionary<int, GroupMap> s_groupsBySeriesId = new Dictionary<int, GroupMap>();

    /// <summary>Cached group maps keyed by top-level Shoko group ID.</summary>
    private static volatile IReadOnlyDictionary<int, GroupMap> s_groupsByGroupId = new Dictionary<int, GroupMap>();

    /// <summary>Tracks whether the group maps have been initialized.</summary>
    private static volatile bool s_isInitialized;

    /// <summary>The mapping-enabled flag that was active when the cache was built.</summary>
    private static volatile bool s_cachedEnabled;

    /// <summary>Lock object for synchronizing group-map initialization.</summary>
    private static readonly Lock s_loadLock = new();

    /// <summary>Metadata service used to rebuild group maps.</summary>
    private static IMetadataService? s_metadataService;

    /// <summary>Warnings collected while the current group maps were built.</summary>
    private static volatile IReadOnlyList<string> s_buildWarnings = [];

    #endregion

    #region Pure Mapping Rules

    /// <summary>Returns whether a Shoko group is an eligible top-level multi-series mapping candidate.</summary>
    /// <param name="groupId">The Shoko group ID.</param>
    /// <param name="topLevelGroupId">The group's top-level group ID.</param>
    /// <param name="distinctMemberCount">The number of distinct <c>AllSeries</c> members.</param>
    /// <returns><c>true</c> when the group should be mapped as one Plex show.</returns>
    public static bool IsEligibleTopLevelGroup(int groupId, int topLevelGroupId, int distinctMemberCount) => groupId > 0 && groupId == topLevelGroupId && distinctMemberCount > 1;

    /// <summary>Removes duplicate and invalid series IDs while preserving the original order.</summary>
    /// <param name="memberIds">Candidate member series IDs.</param>
    /// <returns>Distinct positive series IDs in first-seen order.</returns>
    public static List<int> DistinctMemberIds(IEnumerable<int>? memberIds)
    {
        var seen = new HashSet<int>();
        var distinct = new List<int>();
        foreach (int memberId in memberIds ?? [])
            if (memberId > 0 && seen.Add(memberId))
                distinct.Add(memberId);
        return distinct;
    }

    /// <summary>Selects the Plex show identity series for a mapped group without changing season order.</summary>
    /// <param name="mainSeriesLocalId">The resolved MainSeries local ID, if present.</param>
    /// <param name="mainSeriesId">The group's MainSeriesID fallback.</param>
    /// <param name="memberIds">Distinct member series IDs in <c>AllSeries</c> order.</param>
    /// <returns>The primary series ID, or <c>0</c> when no members exist.</returns>
    public static int ResolvePrimarySeriesId(int? mainSeriesLocalId, int mainSeriesId, IReadOnlyList<int> memberIds)
    {
        if (memberIds == null || memberIds.Count == 0)
            return 0;

        if (mainSeriesLocalId is int mainLocalId && mainLocalId > 0 && memberIds.Contains(mainLocalId))
            return mainLocalId;

        if (mainSeriesId > 0 && memberIds.Contains(mainSeriesId))
            return mainSeriesId;

        return memberIds[0];
    }

    /// <summary>Assigns stable Plex season numbers from <c>AllSeries</c> order, including members that currently have no files.</summary>
    /// <param name="memberIds">Distinct member series IDs in <c>AllSeries</c> order.</param>
    /// <returns>Season numbers keyed by member series ID.</returns>
    public static Dictionary<int, int> AssignSeasonNumbers(IReadOnlyList<int> memberIds)
    {
        var seasonBySeriesId = new Dictionary<int, int>();
        if (memberIds == null)
            return seasonBySeriesId;

        for (int index = 0; index < memberIds.Count; index++)
            seasonBySeriesId[memberIds[index]] = index + 1;
        return seasonBySeriesId;
    }

    /// <summary>Returns mapped season numbers that currently have files, preserving the stable AllSeries season identity.</summary>
    /// <param name="seasonBySeriesId">Stable season numbers keyed by member series ID.</param>
    /// <param name="seriesIdsWithFiles">Member series IDs that currently have mapped files.</param>
    /// <returns>Season numbers that should be advertised to Plex.</returns>
    public static List<int> GetPresentSeasonNumbers(IReadOnlyDictionary<int, int> seasonBySeriesId, IReadOnlySet<int> seriesIdsWithFiles)
    {
        if (seasonBySeriesId == null || seriesIdsWithFiles == null)
            return [];

        return [.. seasonBySeriesId.Where(pair => seriesIdsWithFiles.Contains(pair.Key)).Select(pair => pair.Value).Distinct().OrderBy(static season => season)];
    }

    /// <summary>Selects the earliest AllSeries placement for a shared physical file.</summary>
    /// <param name="placements">Candidate season and episode placements for the same file.</param>
    /// <returns>The owning season and episode, or <c>null</c> when no placements exist.</returns>
    public static (int Season, int Episode)? SelectSharedFileOwner(IEnumerable<(int Season, int Episode)>? placements) =>
        placements?.OrderBy(static placement => placement.Season).ThenBy(static placement => placement.Episode).Cast<(int Season, int Episode)?>().FirstOrDefault();

    /// <summary>Returns whether a manual VFS grouping override conflicts with a mapped Shoko group.</summary>
    /// <param name="overrideSeriesIds">Shoko series IDs resolved from the override line.</param>
    /// <param name="overridePrimaryId">The override line's primary Shoko series ID.</param>
    /// <param name="groupMemberIds">Mapped Shoko group member IDs.</param>
    /// <param name="groupPrimaryId">The mapped group's primary series ID.</param>
    /// <returns><c>true</c> when applying the override would split, regroup, or re-identify the mapped group.</returns>
    public static bool ManualOverrideConflictsWithGroup(IReadOnlyList<int> overrideSeriesIds, int overridePrimaryId, IReadOnlyList<int> groupMemberIds, int groupPrimaryId)
    {
        if (overrideSeriesIds == null || groupMemberIds == null || groupMemberIds.Count <= 1)
            return false;

        var overrideSet = overrideSeriesIds.Where(static id => id > 0).ToHashSet();
        var groupSet = groupMemberIds.Where(static id => id > 0).ToHashSet();
        if (overrideSet.Count == 0 || !overrideSet.Overlaps(groupSet))
            return false;

        return overridePrimaryId != groupPrimaryId || !overrideSet.SetEquals(groupSet);
    }

    /// <summary>Returns the secondary-folder prune policy for a consolidated primary series.</summary>
    /// <param name="groupsEnabled">Whether Shoko group mapping is enabled.</param>
    /// <param name="mappedGroup">Whether the primary series belongs to a mapped Shoko group.</param>
    /// <param name="isCleanBuild">Whether the current build wiped the VFS roots.</param>
    /// <param name="isFiltered">Whether the current build is limited to specific series.</param>
    /// <param name="primaryKeepsMovieFolders">Whether the primary series still generates standalone movie folders.</param>
    /// <returns>Whether secondaries should be pruned, and whether their movie folders should be removed.</returns>
    public static (bool ShouldPrune, bool PruneMovies) GetSecondaryPrunePolicy(bool groupsEnabled, bool mappedGroup, bool isCleanBuild, bool isFiltered, bool primaryKeepsMovieFolders)
    {
        if (isCleanBuild)
            return (false, false);

        if (groupsEnabled && mappedGroup)
            return (true, true);

        return (isFiltered, !primaryKeepsMovieFolders);
    }

    /// <summary>Builds mapped group records from candidate snapshots, skipping ineligible and overlapping groups.</summary>
    /// <param name="groups">Candidate groups, processed in the supplied order.</param>
    /// <returns>Successful maps and any overlap warnings.</returns>
    public static GroupMappingBuildResult BuildMappings(IEnumerable<GroupMappingCandidate>? groups)
    {
        var maps = new List<BuiltGroupMapping>();
        var warnings = new List<string>();
        var mappedSeriesIds = new HashSet<int>();

        foreach (var group in groups ?? [])
        {
            var memberIds = DistinctMemberIds(group.MemberIdsInAllSeriesOrder);
            if (!IsEligibleTopLevelGroup(group.GroupId, group.TopLevelGroupId, memberIds.Count))
                continue;

            var overlappingIds = memberIds.Where(mappedSeriesIds.Contains).ToList();
            if (overlappingIds.Count > 0)
            {
                warnings.Add($"Shoko group {group.GroupId} shares series {string.Join(", ", overlappingIds)} with another mapped group; the later group was skipped to keep each series in one Plex show.");
                continue;
            }

            int primaryId = ResolvePrimarySeriesId(group.MainSeriesLocalId, group.MainSeriesId, memberIds);
            var map = new BuiltGroupMapping(group.GroupId, primaryId, memberIds, AssignSeasonNumbers(memberIds));
            maps.Add(map);
            foreach (int memberId in memberIds)
                mappedSeriesIds.Add(memberId);
        }

        return new GroupMappingBuildResult(maps, warnings);
    }

    /// <summary>Resolves a group ID to its top-level group ID when the group is known.</summary>
    /// <param name="groupId">The raw group ID from Shoko, which may be nested.</param>
    /// <param name="groupsById">Known groups keyed by group ID.</param>
    /// <returns>The top-level group ID, the original ID when the group is missing, or <c>null</c> when <paramref name="groupId"/> is invalid.</returns>
    public static int? ResolveTopLevelGroupId(int groupId, IReadOnlyDictionary<int, GroupLookup>? groupsById)
    {
        if (groupId <= 0)
            return null;

        if (groupsById != null && groupsById.TryGetValue(groupId, out var group))
            return group.TopLevelGroupId > 0 ? group.TopLevelGroupId : group.GroupId;

        return groupId;
    }

    /// <summary>Collects series IDs that must be rebuilt after a series moves between groups.</summary>
    /// <param name="movedSeriesId">The series that moved.</param>
    /// <param name="oldGroupId">The raw old group ID from the Shoko event.</param>
    /// <param name="newGroupId">The raw new group ID from the Shoko event.</param>
    /// <param name="liveGroupsById">Currently available groups, including nested groups.</param>
    /// <param name="cachedMembersByGroupId">Cached mapped members keyed by top-level group ID.</param>
    /// <returns>Series IDs belonging to the affected top-level groups, plus the moved series.</returns>
    public static HashSet<int> CollectSeriesMoveAffectedSeriesIds(
        int movedSeriesId,
        int oldGroupId,
        int newGroupId,
        IReadOnlyDictionary<int, GroupLookup>? liveGroupsById,
        IReadOnlyDictionary<int, IReadOnlyList<int>>? cachedMembersByGroupId
    )
    {
        var affectedIds = new HashSet<int>();
        if (movedSeriesId > 0)
            affectedIds.Add(movedSeriesId);

        foreach (int rawGroupId in new[] { oldGroupId, newGroupId })
        {
            if (rawGroupId <= 0)
                continue;

            int? topLevelGroupId = ResolveTopLevelGroupId(rawGroupId, liveGroupsById);
            AddGroupMembers(affectedIds, rawGroupId, liveGroupsById, cachedMembersByGroupId);
            if (topLevelGroupId is int resolvedId && resolvedId != rawGroupId)
                AddGroupMembers(affectedIds, resolvedId, liveGroupsById, cachedMembersByGroupId);
        }

        // Cached maps are keyed by top-level group ID. A missing nested OldGroupID/NewGroupID
        // cannot be resolved from live lookup, so recover the previous mapped show from the moved series.
        if (cachedMembersByGroupId != null)
            foreach (var cachedGroup in cachedMembersByGroupId)
                if (cachedGroup.Value.Contains(movedSeriesId))
                    foreach (int memberId in cachedGroup.Value)
                        if (memberId > 0)
                            affectedIds.Add(memberId);

        return affectedIds;
    }

    /// <summary>Adds live and cached members for one group ID to an affected-series set.</summary>
    /// <param name="affectedIds">The set being populated.</param>
    /// <param name="groupId">The group ID to expand.</param>
    /// <param name="liveGroupsById">Currently available groups.</param>
    /// <param name="cachedMembersByGroupId">Cached mapped members keyed by group ID.</param>
    private static void AddGroupMembers(HashSet<int> affectedIds, int groupId, IReadOnlyDictionary<int, GroupLookup>? liveGroupsById, IReadOnlyDictionary<int, IReadOnlyList<int>>? cachedMembersByGroupId)
    {
        if (cachedMembersByGroupId != null && cachedMembersByGroupId.TryGetValue(groupId, out var cachedMembers))
            foreach (int memberId in cachedMembers)
                if (memberId > 0)
                    affectedIds.Add(memberId);

        if (liveGroupsById == null || !liveGroupsById.TryGetValue(groupId, out var group))
            return;

        foreach (int memberId in group.AllSeriesIds)
            if (memberId > 0)
                affectedIds.Add(memberId);

        int topLevelGroupId = group.TopLevelGroupId > 0 ? group.TopLevelGroupId : group.GroupId;
        if (topLevelGroupId != groupId && liveGroupsById.TryGetValue(topLevelGroupId, out var topLevelGroup))
            foreach (int memberId in topLevelGroup.AllSeriesIds)
                if (memberId > 0)
                    affectedIds.Add(memberId);
    }

    #endregion

    #region Loading

    /// <summary>Clears cached Shoko group maps so the next lookup rebuilds them from Shoko.</summary>
    public static void Reload()
    {
        lock (s_loadLock)
        {
            s_isInitialized = false;
            s_cachedEnabled = false;
            s_groupsBySeriesId = new Dictionary<int, GroupMap>();
            s_groupsByGroupId = new Dictionary<int, GroupMap>();
            s_buildWarnings = [];
        }
    }

    /// <summary>Rebuilds Shoko group maps immediately so callers can inspect warnings after a reload.</summary>
    /// <param name="metadataService">Shoko metadata service.</param>
    public static void Warm(IMetadataService metadataService)
    {
        if (metadataService == null)
            return;
        EnsureLoaded(metadataService);
    }

    /// <summary>Ensures Shoko group maps are loaded for the supplied metadata service.</summary>
    /// <param name="metadataService">Shoko metadata service.</param>
    private static void EnsureLoaded(IMetadataService metadataService)
    {
        if (s_isInitialized && s_cachedEnabled == UseShokoGroupStructure && ReferenceEquals(s_metadataService, metadataService))
            return;

        lock (s_loadLock)
        {
            if (s_isInitialized && s_cachedEnabled == UseShokoGroupStructure && ReferenceEquals(s_metadataService, metadataService))
                return;

            s_metadataService = metadataService;
            BuildCache(metadataService);
            s_cachedEnabled = UseShokoGroupStructure;
            s_isInitialized = true;
        }
    }

    /// <summary>Rebuilds the in-memory Shoko group maps from the current Shoko library.</summary>
    /// <param name="metadataService">Shoko metadata service.</param>
    private static void BuildCache(IMetadataService metadataService)
    {
        var groupsBySeriesId = new Dictionary<int, GroupMap>();
        var groupsByGroupId = new Dictionary<int, GroupMap>();
        var warnings = new List<string>();

        if (!UseShokoGroupStructure)
        {
            s_groupsBySeriesId = groupsBySeriesId;
            s_groupsByGroupId = groupsByGroupId;
            s_buildWarnings = [];
            return;
        }

        var liveGroups = (metadataService.GetAllShokoGroups() ?? []).OrderBy(static item => item.LocalID).ToList();
        var membersByGroupId = liveGroups.ToDictionary(
            static group => group.LocalID,
            static group => (group.AllSeries ?? []).Where(static series => series.LocalID > 0).DistinctBy(static series => series.LocalID).ToList()
        );
        var buildResult = BuildMappings(
            liveGroups.Select(group => new GroupMappingCandidate(
                group.LocalID,
                group.TopLevelGroupID,
                group.MainSeries?.LocalID,
                group.MainSeriesID,
                DistinctMemberIds((group.AllSeries ?? []).Select(static series => series.LocalID))
            ))
        );
        warnings.AddRange(buildResult.Warnings);

        foreach (var built in buildResult.Maps)
        {
            var members = membersByGroupId.GetValueOrDefault(built.GroupId) ?? [];
            var episodeNumberBySeriesId = new Dictionary<int, IReadOnlyDictionary<int, int>>();
            foreach (var series in members)
                episodeNumberBySeriesId[series.LocalID] = BuildEpisodeNumbers(series);

            var map = new GroupMap(built.GroupId, built.PrimarySeriesId, built.MemberIds, built.SeasonBySeriesId, episodeNumberBySeriesId);
            groupsByGroupId[built.GroupId] = map;
            foreach (int memberId in map.MemberIds)
                groupsBySeriesId[memberId] = map;
        }

        s_groupsBySeriesId = groupsBySeriesId;
        s_groupsByGroupId = groupsByGroupId;
        s_buildWarnings = warnings;
    }

    #endregion

    #region Series Resolution

    /// <summary>Returns whether Shoko group-to-season mapping is enabled.</summary>
    public static bool IsEnabled => UseShokoGroupStructure;

    /// <summary>Returns the primary series ID for a mapped Shoko group member, or <c>null</c> when the series is not mapped.</summary>
    /// <param name="shokoSeriesId">The Shoko series ID to resolve.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>The mapped primary series ID, or <c>null</c>.</returns>
    public static int? TryGetPrimary(int shokoSeriesId, IMetadataService metadataService)
    {
        if (!UseShokoGroupStructure || metadataService == null)
            return null;

        EnsureLoaded(metadataService);
        return s_groupsBySeriesId.TryGetValue(shokoSeriesId, out var map) ? map.PrimarySeriesId : null;
    }

    /// <summary>Returns the mapped member series IDs for a Shoko series, primary first, or <c>null</c> when unmapped.</summary>
    /// <param name="shokoSeriesId">The Shoko series ID to resolve.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>Mapped member IDs with the primary series first, or <c>null</c>.</returns>
    public static IReadOnlyList<int>? TryGetGroup(int shokoSeriesId, IMetadataService metadataService)
    {
        if (!UseShokoGroupStructure || metadataService == null)
            return null;

        EnsureLoaded(metadataService);
        if (!s_groupsBySeriesId.TryGetValue(shokoSeriesId, out var map))
            return null;

        return [map.PrimarySeriesId, .. map.MemberIds.Where(id => id != map.PrimarySeriesId)];
    }

    /// <summary>Returns every currently mapped member series ID belonging to the same Shoko group as <paramref name="shokoSeriesId"/>.</summary>
    /// <param name="shokoSeriesId">The Shoko series ID to inspect.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>Mapped member series IDs, or an empty list when the series is unmapped.</returns>
    public static List<int> GetCachedGroupIds(int shokoSeriesId, IMetadataService metadataService)
    {
        if (!UseShokoGroupStructure || metadataService == null)
            return [];

        EnsureLoaded(metadataService);
        return s_groupsBySeriesId.TryGetValue(shokoSeriesId, out var map) ? [.. map.MemberIds] : [];
    }

    /// <summary>Returns every cached member series ID for a top-level Shoko group, including members that currently have no files.</summary>
    /// <param name="groupId">The top-level Shoko group ID.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>Cached member series IDs, or an empty list when the group is unmapped.</returns>
    public static List<int> GetCachedGroupIdsByGroupId(int groupId, IMetadataService metadataService)
    {
        if (!UseShokoGroupStructure || metadataService == null || groupId <= 0)
            return [];

        EnsureLoaded(metadataService);
        return s_groupsByGroupId.TryGetValue(groupId, out var map) ? [.. map.MemberIds] : [];
    }

    /// <summary>Returns the numbered Plex seasons assigned to a mapped group's members, in Shoko order.</summary>
    /// <param name="series">Any mapped member series.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>Season numbers, or an empty list when the series is unmapped.</returns>
    public static List<int> GetMappedSeasonNumbers(IShokoSeries? series, IMetadataService metadataService)
    {
        if (series == null || !UseShokoGroupStructure)
            return [];

        EnsureLoaded(metadataService);
        return s_groupsBySeriesId.TryGetValue(series.LocalID, out var map) ? [.. map.SeasonBySeriesId.Values.OrderBy(static season => season)] : [];
    }

    /// <summary>Returns warnings collected while the current group maps were built.</summary>
    /// <returns>A snapshot of mapping warnings.</returns>
    public static IReadOnlyList<string> GetBuildWarnings() => s_buildWarnings;

    /// <summary>Returns the mapped top-level Shoko group for a series, or <c>null</c> when the series is unmapped.</summary>
    /// <param name="series">Any mapped member series.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>The mapped top-level group, or <c>null</c>.</returns>
    public static IShokoGroup? TryGetMappedGroup(IShokoSeries? series, IMetadataService metadataService)
    {
        if (series == null || !UseShokoGroupStructure || metadataService == null)
            return null;

        EnsureLoaded(metadataService);
        return s_groupsBySeriesId.TryGetValue(series.LocalID, out var map) ? metadataService.GetShokoGroupByID(map.GroupId) : null;
    }

    /// <summary>Returns whether the series belongs to a mapped multi-series Shoko group.</summary>
    /// <param name="series">The Shoko series to inspect.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns><c>true</c> when group-to-season mapping applies to the series.</returns>
    public static bool IsMappedSeries(IShokoSeries? series, IMetadataService metadataService) => series != null && TryGetPrimary(series.LocalID, metadataService).HasValue;

    /// <summary>Returns whether a series ID is present in the successful mapping cache.</summary>
    /// <param name="shokoSeriesId">The Shoko series ID to inspect.</param>
    /// <returns><c>true</c> when group mapping is enabled and the series was actually mapped.</returns>
    public static bool IsMappedSeriesId(int shokoSeriesId)
    {
        if (!UseShokoGroupStructure || shokoSeriesId <= 0)
            return false;

        if (!s_isInitialized && s_metadataService != null)
            EnsureLoaded(s_metadataService);

        return s_isInitialized && s_cachedEnabled && s_groupsBySeriesId.ContainsKey(shokoSeriesId);
    }

    /// <summary>Installs a mapping cache for unit tests without contacting Shoko.</summary>
    /// <param name="enabled">Whether group mapping should be treated as enabled.</param>
    /// <param name="maps">The mapped groups to expose through cache lookups.</param>
    internal static void InstallTestCache(bool enabled, IEnumerable<BuiltGroupMapping>? maps)
    {
        lock (s_loadLock)
        {
            var groupsBySeriesId = new Dictionary<int, GroupMap>();
            var groupsByGroupId = new Dictionary<int, GroupMap>();
            foreach (var built in maps ?? [])
            {
                var map = new GroupMap(built.GroupId, built.PrimarySeriesId, built.MemberIds, built.SeasonBySeriesId, new Dictionary<int, IReadOnlyDictionary<int, int>>());
                groupsByGroupId[built.GroupId] = map;
                foreach (int memberId in built.MemberIds)
                    groupsBySeriesId[memberId] = map;
            }

            s_groupsBySeriesId = groupsBySeriesId;
            s_groupsByGroupId = groupsByGroupId;
            s_buildWarnings = [];
            s_cachedEnabled = enabled;
            s_isInitialized = true;
            s_metadataService = null;
        }
    }

    /// <summary>Returns cached mapped members keyed by top-level group ID.</summary>
    /// <returns>A snapshot of the current group-member cache.</returns>
    public static IReadOnlyDictionary<int, IReadOnlyList<int>> GetCachedMembersByGroupId()
    {
        var snapshot = new Dictionary<int, IReadOnlyList<int>>();
        foreach (var pair in s_groupsByGroupId)
            snapshot[pair.Key] = pair.Value.MemberIds;
        return snapshot;
    }

    /// <summary>Resolves the Shoko series that owns a mapped Plex season number.</summary>
    /// <param name="primarySeries">The mapped primary/show series.</param>
    /// <param name="seasonNumber">The Plex season number.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>The member series represented by the season, or <c>null</c>.</returns>
    public static IShokoSeries? TryGetSeriesForSeason(IShokoSeries primarySeries, int seasonNumber, IMetadataService metadataService)
    {
        if (seasonNumber <= 0 || !UseShokoGroupStructure)
            return null;

        EnsureLoaded(metadataService);
        if (!s_groupsBySeriesId.TryGetValue(primarySeries.LocalID, out var map))
            return null;

        int? seriesId = map.SeasonBySeriesId.FirstOrDefault(pair => pair.Value == seasonNumber).Key;
        return seriesId > 0 ? metadataService.GetShokoSeriesByID(seriesId.Value) : null;
    }

    /// <summary>Returns the Plex season number assigned to a mapped member series.</summary>
    /// <param name="series">The member series.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>The mapped season number, or <c>null</c>.</returns>
    public static int? TryGetSeasonNumber(IShokoSeries? series, IMetadataService metadataService)
    {
        if (series == null || !UseShokoGroupStructure)
            return null;

        EnsureLoaded(metadataService);
        return s_groupsBySeriesId.TryGetValue(series.LocalID, out var map) && map.SeasonBySeriesId.TryGetValue(series.LocalID, out int season) ? season : null;
    }

    #endregion

    #region Coordinate Remapping

    /// <summary>Remaps original Plex coordinates onto the Shoko group season layout when mapping is enabled.</summary>
    /// <param name="episode">The episode whose series should be remapped.</param>
    /// <param name="coords">The original Plex coordinates.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns>The remapped coordinates, or the original coordinates when mapping does not apply.</returns>
    public static PlexMapping.PlexCoords RemapCoordinates(IEpisode episode, PlexMapping.PlexCoords coords, IMetadataService? metadataService)
    {
        if (!UseShokoGroupStructure || metadataService == null || episode is not IShokoEpisode shokoEpisode)
            return coords;

        EnsureLoaded(metadataService);
        if (!s_groupsBySeriesId.TryGetValue(shokoEpisode.ShokoSeriesID, out var map) || !map.SeasonBySeriesId.TryGetValue(shokoEpisode.ShokoSeriesID, out int groupSeason))
            return coords;

        int episodeNumber =
            map.EpisodeNumberBySeriesId.TryGetValue(shokoEpisode.ShokoSeriesID, out var episodeNumbers) && episodeNumbers.TryGetValue(shokoEpisode.LocalID, out int mappedEpisode)
                ? mappedEpisode
                : Math.Max(1, coords.Episode);

        return new PlexMapping.PlexCoords
        {
            Season = groupSeason,
            Episode = episodeNumber,
            EndEpisode = null,
        };
    }

    /// <summary>Returns whether TMDB episode numbering should be skipped for the episode's series.</summary>
    /// <param name="episode">The episode to inspect.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <returns><c>true</c> when Shoko group mapping owns the series layout.</returns>
    public static bool ShouldBypassTmdbNumbering(IEpisode episode, IMetadataService? metadataService) =>
        metadataService != null && episode is IShokoEpisode shokoEpisode && TryGetPrimary(shokoEpisode.ShokoSeriesID, metadataService).HasValue;

    #endregion

    #region Internal Helpers

    /// <summary>Assigns unique Plex episode numbers inside one group-member season, preserving the member's internal order.</summary>
    /// <param name="series">The member series.</param>
    /// <returns>Episode numbers keyed by Shoko episode ID.</returns>
    private static Dictionary<int, int> BuildEpisodeNumbers(IShokoSeries series)
    {
        var numbered = new Dictionary<int, int>();
        var usedNumbers = new HashSet<int>();
        var episodes = series.Episodes.Where(static episode => !MapHelper.IsHidden(episode) && episode.Videos.Any(static video => !video.IsIgnored)).ToList();

        var regulars = episodes
            .Where(static episode => episode.Type == EpisodeType.Episode)
            .OrderBy(static episode => episode.SeasonNumber ?? PlexConstants.SeasonStandard)
            .ThenBy(static episode => episode.EpisodeNumber)
            .ThenBy(static episode => episode.LocalID)
            .ToList();
        bool flattenRegulars = regulars.Select(static episode => episode.SeasonNumber ?? PlexConstants.SeasonStandard).Distinct().Skip(1).Any();

        if (flattenRegulars)
        {
            for (int index = 0; index < regulars.Count; index++)
            {
                numbered[regulars[index].LocalID] = index + 1;
                usedNumbers.Add(index + 1);
            }
        }
        else
        {
            foreach (var episode in regulars)
            {
                int episodeNumber = Math.Max(1, episode.EpisodeNumber);
                while (!usedNumbers.Add(episodeNumber))
                    episodeNumber++;
                numbered[episode.LocalID] = episodeNumber;
            }
        }

        int nextEpisode = usedNumbers.Count > 0 ? usedNumbers.Max() + 1 : 1;
        foreach (
            var episode in episodes
                .Where(static episode => episode.Type != EpisodeType.Episode)
                .OrderBy(static episode => GetEpisodeTypeOrder(episode.Type))
                .ThenBy(static episode => episode.EpisodeNumber)
                .ThenBy(static episode => episode.LocalID)
        )
        {
            numbered[episode.LocalID] = nextEpisode;
            nextEpisode++;
        }

        return numbered;
    }

    /// <summary>Orders non-regular episode types after regular episodes inside a group-member season.</summary>
    /// <param name="type">The Shoko episode type.</param>
    /// <returns>A stable sort key.</returns>
    private static int GetEpisodeTypeOrder(EpisodeType type) =>
        type == EpisodeType.Special ? 1
        : type == EpisodeType.Credits ? 2
        : type == EpisodeType.Trailer ? 3
        : type == EpisodeType.Parody ? 4
        : type == EpisodeType.Other ? 5
        : 6;

    #endregion
}
