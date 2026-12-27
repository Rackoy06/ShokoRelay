using System.Globalization;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Metadata.CrossReferences;

namespace ShokoRelay.Helpers;

/// <summary>Defines a mapping rule for custom VFS coordinate overrides.</summary>
/// <param name="Type">The source episode type to match.</param>
/// <param name="StartEp">The starting episode number to match.</param>
/// <param name="EndEp">The ending episode number to match (inclusive).</param>
/// <param name="TargetSeason">The target Plex season number.</param>
/// <param name="TargetEpisodeStart">The starting target Plex episode number.</param>
public sealed record CustomCoordRule(EpisodeType Type, int StartEp, int EndEp, int TargetSeason, int TargetEpisodeStart);

/// <summary>Parses an optional <see cref="ShokoRelayConstants.FileVfsOverrides"/> file to group multiple Shoko series IDs together.</summary>
public static class OverrideHelper
{
    #region Setup & Constants

    /// <summary>Cached dictionary of primary to secondary series ID manual mappings.</summary>
    private static volatile IReadOnlyDictionary<int, List<int>> s_groups = new Dictionary<int, List<int>>();

    /// <summary>Cached dictionary of custom episode coordinate overrides for specific secondary series.</summary>
    private static volatile IReadOnlyDictionary<int, List<CustomCoordRule>> s_coordOverrides = new Dictionary<int, List<CustomCoordRule>>();

    /// <summary>JIT Cache for automatically merged TMDB series groups.</summary>
    private static readonly ConcurrentDictionary<string, List<int>> s_tmdbGroups = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tracks whether the override groups have been initialized.</summary>
    private static volatile bool s_isInitialized;

    /// <summary>Lock object for synchronizing override initialization.</summary>
    private static readonly Lock s_loadLock = new();

    /// <summary>The absolute path to the VFS overrides CSV file.</summary>
    private static string OverridesPath => Path.Combine(ConfigDirectory, ShokoRelayConstants.FileVfsOverrides);

    #endregion

    #region Loading Logic

    /// <summary>Ensures the override groups are loaded into the memory cache.</summary>
    public static void EnsureLoaded()
    {
        if (s_isInitialized)
            return;
        lock (s_loadLock)
        {
            if (s_isInitialized)
                return;
            LoadInternal();
            s_isInitialized = true;
        }
    }

    /// <summary>Forces a fresh reload of the overrides from the disk into the memory cache.</summary>
    public static void Reload()
    {
        lock (s_loadLock)
        {
            LoadInternal();
            s_isInitialized = true;
        }
    }

    /// <summary>Loads manual VFS series override groups from disk.</summary>
    private static void LoadInternal()
    {
        var newGroups = new Dictionary<int, List<int>>();
        var newCoordOverrides = new Dictionary<int, List<CustomCoordRule>>();
        string path = OverridesPath;
        void AddGroup(List<int> ids) => ids.ForEach(id => newGroups.TryAdd(id, ids));

        // Load Manual CSV Overrides
        if (File.Exists(path))
            try
            {
                foreach (var rawLine in VfsShared.ReadLinesShared(path))
                {
                    var line = rawLine.Trim();
                    if (line.Length == 0 || line[0] == '#')
                        continue;

                    var parts = TextHelper.SplitCsvLine(line).Select(part => part.Trim()).Where(part => part.Length > 0).ToList();
                    if (parts.Count == 0)
                        continue;

                    var (primaryId, primaryRules) = ParsePart(parts[0]);
                    if (primaryId <= 0)
                        continue;

                    if (primaryRules != null)
                        newCoordOverrides[primaryId] = primaryRules;

                    var group = new List<int> { primaryId };

                    for (int partIndex = 1; partIndex < parts.Count; partIndex++)
                    {
                        var (secondaryId, secondaryRules) = ParsePart(parts[partIndex]);
                        if (secondaryId <= 0)
                            continue;

                        if (secondaryRules != null)
                            newCoordOverrides[secondaryId] = secondaryRules;

                        group.Add(secondaryId);
                    }

                    if (group.Count >= 2)
                        AddGroup([.. group.Distinct()]);
                }
            }
            catch { }

        // Atomic swap & cache clear
        s_groups = newGroups;
        s_coordOverrides = newCoordOverrides;
        s_tmdbGroups.Clear();
        GroupMappingHelper.Reload();
    }

    /// <summary>Validates raw <c>anidb_vfs_overrides.csv</c> content for dead syntax/characters and missing AniDB series in Shoko.</summary>
    /// <param name="content">The raw CSV text to validate.</param>
    /// <param name="metadataService">Metadata service used to verify AniDB ID existence in Shoko.</param>
    /// <returns>A tuple of blocking syntax errors and non-blocking AniDB existence or duplicate warnings.</returns>
    public static (List<string> Errors, List<string> Warnings) ValidateOverrides(string? content, IMetadataService metadataService)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(content))
            return (errors, warnings);

        var seenAniDbIds = new Dictionary<int, int>();
        using var reader = new StringReader(content);
        string? rawLine;
        int lineNumber = 0;

        while ((rawLine = reader.ReadLine()) != null)
        {
            lineNumber++;
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '#')
                continue;

            if (trimmed.Contains('#'))
            {
                errors.Add($"Line {lineNumber}: Inline '#' comments are not supported; move comments to their own '#' line.");
                continue;
            }

            var rawParts = trimmed.Split(',');
            if (rawParts.Any(static part => string.IsNullOrWhiteSpace(part)))
            {
                errors.Add($"Line {lineNumber}: Empty comma-separated entry found (remove extra or trailing commas).");
                continue;
            }

            var lineIds = new List<int>();
            bool hasCoordinates = false;
            bool lineHasError = false;

            foreach (var rawPart in rawParts)
            {
                string part = rawPart.Trim();
                if (part.Contains(';'))
                {
                    var semiParts = part.Split(';');
                    if (semiParts.Length > 2)
                    {
                        errors.Add($"Line {lineNumber}: Token '{part}' contains multiple ';' separators.");
                        lineHasError = true;
                        continue;
                    }

                    string idText = semiParts[0].Trim();
                    string coordText = semiParts[1].Trim();
                    if (!int.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int anidbId) || anidbId <= 0)
                    {
                        errors.Add($"Line {lineNumber}: Invalid AniDB ID '{idText}' in '{part}'.");
                        lineHasError = true;
                        continue;
                    }

                    if (string.IsNullOrEmpty(coordText))
                    {
                        errors.Add($"Line {lineNumber}: Missing coordinate rules after ';' in '{part}'.");
                        lineHasError = true;
                        continue;
                    }

                    foreach (var rawRule in coordText.Split('|'))
                    {
                        string ruleText = rawRule.Trim();
                        if (string.IsNullOrEmpty(ruleText))
                        {
                            errors.Add($"Line {lineNumber}: Empty '|' rule in '{part}' (remove extra or trailing '|').");
                            lineHasError = true;
                            continue;
                        }

                        var match = TextHelper.CustomCoordRegex().Match(ruleText);
                        if (!match.Success)
                        {
                            errors.Add($"Line {lineNumber}: Invalid coordinate rule '{ruleText}' in '{part}'.");
                            lineHasError = true;
                            continue;
                        }

                        int startEpisode = 0;
                        if (match.Groups[2].Success && (!int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out startEpisode) || startEpisode <= 0))
                        {
                            errors.Add($"Line {lineNumber}: Invalid start episode in '{ruleText}'.");
                            lineHasError = true;
                            continue;
                        }

                        if (
                            match.Groups[3].Success
                            && match.Groups[3].Value != "*"
                            && (!int.TryParse(match.Groups[3].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int endEpisode) || endEpisode < startEpisode)
                        )
                        {
                            errors.Add($"Line {lineNumber}: Invalid episode range '{ruleText}'.");
                            lineHasError = true;
                            continue;
                        }

                        if (
                            !int.TryParse(match.Groups[4].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int targetSeason)
                            || targetSeason < 0
                            || (match.Groups[5].Success && (!int.TryParse(match.Groups[5].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int targetEpisode) || targetEpisode <= 0))
                        )
                        {
                            errors.Add($"Line {lineNumber}: Season or episode number out of range in '{ruleText}'.");
                            lineHasError = true;
                            continue;
                        }

                        hasCoordinates = true;
                    }

                    lineIds.Add(anidbId);
                }
                else
                {
                    if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int anidbId) || anidbId <= 0)
                    {
                        errors.Add($"Line {lineNumber}: Invalid token '{part}' (expected positive AniDB ID, comma-separated IDs, or ';S##E##' rule).");
                        lineHasError = true;
                        continue;
                    }

                    lineIds.Add(anidbId);
                }
            }

            if (lineHasError)
                continue;

            if (lineIds.Count == 1 && !hasCoordinates)
            {
                errors.Add($"Line {lineNumber}: Single AniDB ID '{lineIds[0]}' without merged IDs or ';S##E##' coordinate rules has no effect.");
                continue;
            }

            for (int partIndex = 0; partIndex < lineIds.Count; partIndex++)
            {
                int anidbId = lineIds[partIndex];
                if (seenAniDbIds.TryGetValue(anidbId, out int firstLine))
                    warnings.Add($"Line {lineNumber}: AniDB ID {anidbId} already appears on line {firstLine}; only the first occurrence will apply.");
                else
                    seenAniDbIds[anidbId] = lineNumber;

                if (metadataService.GetShokoSeriesByAnidbID(anidbId) == null)
                    warnings.Add(
                        partIndex == 0
                            ? $"Line {lineNumber}: Primary AniDB ID {anidbId} was not found in Shoko (line will have no effect until imported)."
                            : $"Line {lineNumber}: AniDB ID {anidbId} was not found in Shoko."
                    );
            }

            if (UseShokoGroupStructure)
            {
                foreach (string warning in CollectMappedGroupOverrideWarnings(lineNumber, lineIds, hasCoordinates, metadataService))
                    warnings.Add(warning);
            }
        }

        return (errors, warnings);
    }

    /// <summary>Returns active warnings for loaded manual overrides that conflict with mapped Shoko groups.</summary>
    /// <param name="metadataService">Metadata service used to resolve override and group membership.</param>
    /// <returns>Conflict warnings for the currently loaded override file.</returns>
    public static List<string> GetActiveGroupConflictWarnings(IMetadataService metadataService)
    {
        EnsureLoaded();
        var warnings = new List<string>();
        if (!UseShokoGroupStructure || metadataService == null)
            return warnings;

        var seenPrimaries = new HashSet<int>();
        foreach (var manualGroup in s_groups.Values)
        {
            if (manualGroup.Count < 2 || !seenPrimaries.Add(manualGroup[0]))
                continue;

            foreach (string warning in CollectMappedGroupOverrideWarnings(null, manualGroup, manualGroup.Any(s_coordOverrides.ContainsKey), metadataService))
                warnings.Add(warning);
        }

        foreach (int anidbId in s_coordOverrides.Keys)
            if (!s_groups.ContainsKey(anidbId) && metadataService.GetShokoSeriesByAnidbID(anidbId) is { } mappedSeries && GroupMappingHelper.IsMappedSeries(mappedSeries, metadataService))
                warnings.Add($"Coordinate overrides for AniDB ID {anidbId} are ignored while Use Shoko Group Structure maps that series as a group season.");

        return warnings;
    }

    /// <summary>Collects independent grouping and coordinate warnings for one override line.</summary>
    /// <param name="lineNumber">The CSV line number, or <c>null</c> for already-loaded overrides.</param>
    /// <param name="lineAnidbIds">AniDB IDs on the line, primary first.</param>
    /// <param name="hasCoordinates">Whether the line also contains coordinate rules.</param>
    /// <param name="metadataService">Metadata service used to resolve series and mapped groups.</param>
    /// <returns>Warnings for grouping conflicts, ignored coordinates, and incomplete ID resolution.</returns>
    public static List<string> CollectMappedGroupOverrideWarnings(int? lineNumber, IReadOnlyList<int> lineAnidbIds, bool hasCoordinates, IMetadataService metadataService)
    {
        var warnings = new List<string>();
        if (!UseShokoGroupStructure || metadataService == null || lineAnidbIds == null || lineAnidbIds.Count == 0)
            return warnings;

        var resolvedSeries = new List<(int AnidbId, int LocalId)>();
        var unresolvedIds = new List<int>();
        foreach (int anidbId in lineAnidbIds)
        {
            if (metadataService.GetShokoSeriesByAnidbID(anidbId) is { } series)
                resolvedSeries.Add((series.AnidbAnimeID, series.LocalID));
            else
                unresolvedIds.Add(anidbId);
        }

        return CollectMappedGroupOverrideWarningsFromResolved(
            lineNumber,
            lineAnidbIds,
            resolvedSeries,
            unresolvedIds,
            hasCoordinates,
            localId => GroupMappingHelper.TryGetGroup(localId, metadataService),
            localId => GroupMappingHelper.TryGetPrimary(localId, metadataService),
            localId => GroupMappingHelper.IsMappedSeriesId(localId) || (metadataService.GetShokoSeriesByID(localId) is { } series && GroupMappingHelper.IsMappedSeries(series, metadataService))
        );
    }

    /// <summary>Collects grouping and coordinate warnings from already resolved override IDs.</summary>
    /// <param name="lineNumber">The CSV line number, or <c>null</c> for already-loaded overrides.</param>
    /// <param name="lineAnidbIds">AniDB IDs on the line, primary first.</param>
    /// <param name="resolvedSeries">Successfully resolved AniDB and Shoko series IDs.</param>
    /// <param name="unresolvedAnidbIds">AniDB IDs that could not be resolved.</param>
    /// <param name="hasCoordinates">Whether the line also contains coordinate rules.</param>
    /// <param name="getMappedMembers">Lookup for mapped group member Shoko IDs.</param>
    /// <param name="getMappedPrimary">Lookup for the mapped group primary Shoko ID.</param>
    /// <param name="isMappedSeries">Lookup for whether a Shoko series ID is mapped.</param>
    /// <returns>Warnings for grouping conflicts, ignored coordinates, and incomplete ID resolution.</returns>
    public static List<string> CollectMappedGroupOverrideWarningsFromResolved(
        int? lineNumber,
        IReadOnlyList<int> lineAnidbIds,
        IReadOnlyList<(int AnidbId, int LocalId)> resolvedSeries,
        IReadOnlyList<int> unresolvedAnidbIds,
        bool hasCoordinates,
        Func<int, IReadOnlyList<int>?> getMappedMembers,
        Func<int, int?> getMappedPrimary,
        Func<int, bool> isMappedSeries
    )
    {
        var warnings = new List<string>();
        string prefix = lineNumber is int number ? $"Line {number}: " : "";

        if (unresolvedAnidbIds.Count > 0)
            warnings.Add($"{prefix}Validation was incomplete because AniDB ID(s) {string.Join(", ", unresolvedAnidbIds)} could not be resolved in Shoko.");

        if (lineAnidbIds.Count >= 2 && resolvedSeries.Count > 0)
        {
            foreach (var series in resolvedSeries)
            {
                if (getMappedMembers(series.LocalId) is not { Count: > 1 } mappedMembers)
                    continue;
                if (getMappedPrimary(series.LocalId) is not int groupPrimaryId)
                    continue;

                var overrideIds = resolvedSeries.Select(static item => item.LocalId).ToList();
                if (!GroupMappingHelper.ManualOverrideConflictsWithGroup(overrideIds, overrideIds[0], mappedMembers, groupPrimaryId))
                    continue;

                warnings.Add(
                    $"{prefix}Manual VFS override AniDB [{string.Join(", ", resolvedSeries.Select(static item => item.AnidbId))}] / Shoko [{string.Join(", ", overrideIds)}] conflicts with mapped Shoko group {groupPrimaryId} members [{string.Join(", ", mappedMembers)}]; the Shoko group mapping was kept."
                );
                break;
            }
        }

        if (hasCoordinates)
            foreach (var mappedSeries in resolvedSeries.Where(series => isMappedSeries(series.LocalId)))
                warnings.Add(
                    $"{prefix}Coordinate overrides for AniDB ID {mappedSeries.AnidbId} (Shoko series {mappedSeries.LocalId}) are ignored while Use Shoko Group Structure maps that series as a group season."
                );

        return warnings;
    }

    /// <summary>Returns whether a loaded manual grouping override conflicts with a mapped Shoko group.</summary>
    /// <param name="manualAnidbIds">AniDB IDs from the override line, primary first.</param>
    /// <param name="metadataService">Metadata service used to resolve series and groups.</param>
    /// <returns><c>true</c> when the override should be ignored in favour of the Shoko group.</returns>
    private static bool ManualGroupConflictsWithMappedShokoGroup(IReadOnlyList<int> manualAnidbIds, IMetadataService? metadataService)
    {
        if (!UseShokoGroupStructure || metadataService == null || manualAnidbIds == null || manualAnidbIds.Count < 2)
            return false;

        var overrideSeries = manualAnidbIds.Select(metadataService.GetShokoSeriesByAnidbID).OfType<IShokoSeries>().ToList();
        return TryDescribeMappedGroupConflict(overrideSeries, metadataService) != null;
    }

    /// <summary>Describes a conflict between resolved override series and a mapped Shoko group.</summary>
    /// <param name="overrideSeries">Resolved override series, primary first.</param>
    /// <param name="metadataService">Metadata service used to resolve mapped groups.</param>
    /// <returns>A warning message, or <c>null</c> when no conflict exists.</returns>
    private static string? TryDescribeMappedGroupConflict(IReadOnlyList<IShokoSeries> overrideSeries, IMetadataService metadataService)
    {
        if (overrideSeries.Count == 0)
            return null;

        foreach (var series in overrideSeries)
        {
            if (GroupMappingHelper.TryGetGroup(series.LocalID, metadataService) is not { Count: > 1 } mappedMembers)
                continue;
            if (GroupMappingHelper.TryGetPrimary(series.LocalID, metadataService) is not int groupPrimaryId)
                continue;

            var overrideIds = overrideSeries.Select(static item => item.LocalID).ToList();
            if (!GroupMappingHelper.ManualOverrideConflictsWithGroup(overrideIds, overrideIds[0], mappedMembers, groupPrimaryId))
                continue;

            return $"Manual VFS override AniDB [{string.Join(", ", overrideSeries.Select(static item => item.AnidbAnimeID))}] / Shoko [{string.Join(", ", overrideIds)}] conflicts with mapped Shoko group {groupPrimaryId} members [{string.Join(", ", mappedMembers)}]; the Shoko group mapping was kept.";
        }

        return null;
    }

    /// <summary>Parses an AniDB ID and optional custom coordinate rules from an override token.</summary>
    /// <param name="part">The raw CSV token to parse.</param>
    /// <returns>A tuple containing the AniDB ID and any parsed coordinate rules.</returns>
    private static (int Id, List<CustomCoordRule>? Rules) ParsePart(string part)
    {
        int anidbId = 0;
        List<CustomCoordRule>? ruleList = null;

        int separatorIndex = part.IndexOf(';');
        if (separatorIndex > 0)
        {
            var idText = part[..separatorIndex].Trim();
            var coordText = part[(separatorIndex + 1)..].Trim();
            if (int.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out anidbId) && anidbId > 0)
            {
                ruleList = [];
                foreach (var ruleText in coordText.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var match = TextHelper.CustomCoordRegex().Match(ruleText);
                    if (!match.Success)
                        continue;

                    string typePrefix = match.Groups[1].Value;
                    EpisodeType episodeType = EpisodeType.FromPrefix(typePrefix.ToUpperInvariant());

                    int startEpisode = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 1;
                    int endEpisode =
                        match.Groups[3].Success ? (match.Groups[3].Value == "*" ? int.MaxValue : int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture))
                        : match.Groups[2].Success ? startEpisode
                        : int.MaxValue;
                    if (endEpisode < startEpisode)
                        continue;

                    int targetSeason = int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture);
                    int targetEpisode = match.Groups[5].Success ? int.Parse(match.Groups[5].Value, CultureInfo.InvariantCulture) : 1;

                    ruleList.Add(new CustomCoordRule(episodeType, startEpisode, endEpisode, targetSeason, targetEpisode));
                }
            }
        }
        else if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedId))
            anidbId = parsedId;

        return (anidbId, ruleList?.Count > 0 ? ruleList : null);
    }

    #endregion

    #region Series Resolution

    /// <summary>Return the primary series id for the given Shoko series ID according to overrides and auto-merges.</summary>
    /// <param name="shokoSeriesId">The input series ID.</param>
    /// <param name="metadataService">Service used to resolve series mappings.</param>
    /// <param name="anidbAnimeId">Optional AniDB anime ID fallback when the series is no longer in the database.</param>
    /// <returns>The primary Shoko series ID, or the original ID if no override exists.</returns>
    public static int GetPrimary(int shokoSeriesId, IMetadataService metadataService, int? anidbAnimeId = null)
    {
        EnsureLoaded();

        var series = metadataService?.GetShokoSeriesByID(shokoSeriesId);
        int animeId = series?.AnidbAnimeID ?? anidbAnimeId ?? 0;

        int? manualPrimaryId = null;
        bool manualConflicts = false;
        if (EnforceTmdbNumbering && animeId > 0 && s_groups.TryGetValue(animeId, out var manualGroup) && manualGroup.Count > 0)
        {
            manualConflicts = ManualGroupConflictsWithMappedShokoGroup(manualGroup, metadataService);
            if (!manualConflicts)
                manualPrimaryId = metadataService?.GetShokoSeriesByAnidbID(manualGroup[0])?.LocalID ?? shokoSeriesId;
        }

        int? mappedGroupPrimaryId = metadataService != null ? GroupMappingHelper.TryGetPrimary(shokoSeriesId, metadataService) : null;
        int? tmdbPrimaryId = null;
        if (manualPrimaryId == null && mappedGroupPrimaryId == null && EnforceTmdbNumbering && animeId > 0 && Settings.Advanced.MergeTmdbSeries)
        {
            if (series?.GetLinkedSeries(MetadataSource.TMDB)?.FirstOrDefault() is { } tmdbSeries && !string.IsNullOrWhiteSpace(tmdbSeries.ID.ID))
            {
                if (s_tmdbGroups.TryGetValue(tmdbSeries.ID.ID, out var linkedCachedGroup) && linkedCachedGroup.Count > 0)
                {
                    if (metadataService!.GetShokoSeriesByAnidbID(linkedCachedGroup[0]) is { } cachedPrimary)
                        tmdbPrimaryId = cachedPrimary.LocalID;
                    else
                        s_tmdbGroups.TryRemove(tmdbSeries.ID.ID, out _);
                }

                if (tmdbPrimaryId == null)
                {
                    var group = GetGroup(shokoSeriesId, metadataService!);
                    tmdbPrimaryId = group.Count > 0 ? group[0] : shokoSeriesId;
                }
            }
            else if (s_tmdbGroups.Values.FirstOrDefault(group => group.Contains(animeId)) is { Count: > 0 } cachedGroup)
                tmdbPrimaryId = metadataService?.GetShokoSeriesByAnidbID(cachedGroup[0])?.LocalID ?? shokoSeriesId;
        }

        return ChoosePrimarySeriesId(shokoSeriesId, MergeSeriesForVfs, EnforceTmdbNumbering, manualPrimaryId, manualConflicts, mappedGroupPrimaryId, tmdbPrimaryId);
    }

    /// <summary>Retrieve the full group of series IDs associated with the specified series ID.</summary>
    /// <param name="shokoSeriesId">The input series ID.</param>
    /// <param name="metadataService">Service used to resolve series mappings.</param>
    /// <returns>A list of Shoko series IDs in the group (primary first).</returns>
    public static IReadOnlyList<int> GetGroup(int shokoSeriesId, IMetadataService metadataService)
    {
        EnsureLoaded();

        if (metadataService?.GetShokoSeriesByID(shokoSeriesId) is not { } series || !MergeSeriesForVfs)
            return [shokoSeriesId];

        // 1. Manual override takes precedence unless it conflicts with an enabled Shoko group mapping
        if (EnforceTmdbNumbering && series.AnidbAnimeID > 0 && s_groups.TryGetValue(series.AnidbAnimeID, out var manualGroup) && manualGroup.Count > 0)
        {
            if (!ManualGroupConflictsWithMappedShokoGroup(manualGroup, metadataService))
                return metadataService.GetShokoSeriesByAnidbID(manualGroup[0]) is null
                    ? [shokoSeriesId]
                    : [.. manualGroup.Select(metadataService.GetShokoSeriesByAnidbID).OfType<IShokoSeries>().Select(static shokoSeries => shokoSeries.LocalID)];
        }

        // 2. Shoko group mapping takes precedence over TMDB auto-merge
        if (GroupMappingHelper.TryGetGroup(shokoSeriesId, metadataService) is { Count: > 0 } shokoGroup)
            return shokoGroup;

        if (!EnforceTmdbNumbering || series.AnidbAnimeID <= 0)
            return [shokoSeriesId];

        // 3. Auto TMDB Merge Just-In-Time Resolution
        if (Settings.Advanced.MergeTmdbSeries && series.GetLinkedSeries(MetadataSource.TMDB)?.FirstOrDefault() is { } tmdbSeries && !string.IsNullOrWhiteSpace(tmdbSeries.ID.ID))
        {
            string tmdbIdText = tmdbSeries.ID.ID;
            if (s_tmdbGroups.TryGetValue(tmdbIdText, out var cachedGroup))
                return [.. cachedGroup.Select(metadataService.GetShokoSeriesByAnidbID).OfType<IShokoSeries>().Select(static shokoSeries => shokoSeries.LocalID)];

            var xrefs = metadataService.GetCrossReferencesForProviderEntry(tmdbSeries.ID).OfType<IMetadataSeriesCrossReference>().ToList();
            if (xrefs.Count > 1)
            {
                var groupIds = xrefs
                    .Select(static xref => xref.AnidbAnimeID)
                    .Distinct()
                    .Select(metadataService.GetShokoSeriesByAnidbID)
                    .OfType<IShokoSeries>()
                    .OrderBy(static seriesItem => seriesItem.AirDate ?? PartialDateOnly.MaxValue)
                    .ThenBy(static seriesItem => seriesItem.AnidbAnimeID)
                    .Select(static seriesItem => seriesItem.AnidbAnimeID)
                    .ToList();

                if (groupIds.Count > 1)
                {
                    s_tmdbGroups[tmdbIdText] = groupIds;
                    return [.. groupIds.Select(metadataService.GetShokoSeriesByAnidbID).OfType<IShokoSeries>().Select(static seriesItem => seriesItem.LocalID)];
                }
            }

            // Single-item result or isolated series: cache to prevent re-querying
            s_tmdbGroups[tmdbIdText] = [series.AnidbAnimeID];
        }

        return [shokoSeriesId];
    }

    /// <summary>Returns Shoko series IDs currently cached in any manual or auto-merged group containing the specified AniDB anime ID.</summary>
    /// <param name="anidbAnimeId">The AniDB anime ID to inspect prior to reloading.</param>
    /// <param name="metadataService">Service used to resolve AniDB anime IDs to Shoko series IDs.</param>
    /// <returns>A list of Shoko series IDs currently associated with the AniDB anime ID.</returns>
    public static List<int> GetCachedGroupIds(int anidbAnimeId, IMetadataService metadataService)
    {
        EnsureLoaded();
        if (anidbAnimeId <= 0)
            return [];

        var results = new HashSet<int>();
        if (s_groups.TryGetValue(anidbAnimeId, out var manualGroup))
            foreach (int memberAnidbId in manualGroup)
                if (metadataService.GetShokoSeriesByAnidbID(memberAnidbId) is { } memberSeries)
                    results.Add(memberSeries.LocalID);

        foreach (var tmdbGroup in s_tmdbGroups.Values)
            if (tmdbGroup.Contains(anidbAnimeId))
                foreach (int memberAnidbId in tmdbGroup)
                    if (metadataService.GetShokoSeriesByAnidbID(memberAnidbId) is { } memberSeries)
                        results.Add(memberSeries.LocalID);

        if (metadataService.GetShokoSeriesByAnidbID(anidbAnimeId) is { } shokoSeries)
            foreach (int mappedId in GroupMappingHelper.GetCachedGroupIds(shokoSeries.LocalID, metadataService))
                results.Add(mappedId);

        return [.. results];
    }

    /// <summary>Retrieves manual VFS coordinates for a specific episode, if defined in the overrides file.</summary>
    /// <param name="anidbAnimeId">The AniDB Anime ID the episode belongs to.</param>
    /// <param name="type">The source episode type to match against.</param>
    /// <param name="episodeNumber">The numeric episode number of the specific type.</param>
    /// <param name="metadataService">Optional metadata service used to verify that the override line's primary series exists in Shoko.</param>
    /// <returns>The overridden season and episode coordinates, or null if unconfigured or aborted.</returns>
    public static (int Season, int Episode)? GetCustomCoords(int anidbAnimeId, EpisodeType type, int episodeNumber, IMetadataService? metadataService = null)
    {
        EnsureLoaded();
        if (metadataService != null && s_groups.TryGetValue(anidbAnimeId, out var manualGroup) && manualGroup.Count > 0 && metadataService.GetShokoSeriesByAnidbID(manualGroup[0]) is null)
            return null;

        // Mapped Shoko groups own season layout; ignore coordinate overrides that would move those episodes.
        if (
            ShouldIgnoreMappedGroupCoordinates(
                UseShokoGroupStructure,
                metadataService?.GetShokoSeriesByAnidbID(anidbAnimeId) is { } mappedSeries && GroupMappingHelper.IsMappedSeries(mappedSeries, metadataService)
            )
        )
            return null;

        if (s_coordOverrides.TryGetValue(anidbAnimeId, out var rules))
            foreach (var rule in rules)
                if (rule.Type == type && episodeNumber >= rule.StartEp && episodeNumber <= rule.EndEp)
                    return (rule.TargetSeason, rule.TargetEpisodeStart + (episodeNumber - rule.StartEp));

        return null;
    }

    /// <summary>Returns whether coordinate overrides must be ignored because Shoko group mapping owns the series layout.</summary>
    /// <param name="groupsEnabled">Whether Shoko group mapping is enabled.</param>
    /// <param name="isMappedSeries">Whether the series is present in the successful mapping cache.</param>
    /// <returns><c>true</c> when coordinate overrides should be ignored.</returns>
    public static bool ShouldIgnoreMappedGroupCoordinates(bool groupsEnabled, bool isMappedSeries) => groupsEnabled && isMappedSeries;

    /// <summary>Chooses the primary series ID from manual, Shoko-group, and TMDB mapping inputs.</summary>
    /// <param name="shokoSeriesId">The original Shoko series ID.</param>
    /// <param name="mergeSeries">Whether any series consolidation is enabled.</param>
    /// <param name="enforceTmdbNumbering">Whether manual overrides and TMDB merges may apply.</param>
    /// <param name="manualPrimaryId">The resolved manual-override primary, if the override applies.</param>
    /// <param name="manualConflicts">Whether the manual override conflicts with a mapped Shoko group.</param>
    /// <param name="mappedGroupPrimaryId">The mapped Shoko group primary, if the series is mapped.</param>
    /// <param name="tmdbPrimaryId">The TMDB auto-merge primary, if one exists.</param>
    /// <returns>The primary series ID that production grouping should use.</returns>
    public static int ChoosePrimarySeriesId(int shokoSeriesId, bool mergeSeries, bool enforceTmdbNumbering, int? manualPrimaryId, bool manualConflicts, int? mappedGroupPrimaryId, int? tmdbPrimaryId)
    {
        if (!mergeSeries)
            return shokoSeriesId;
        if (enforceTmdbNumbering && manualPrimaryId is int manualId && !manualConflicts)
            return manualId;
        if (mappedGroupPrimaryId is int groupPrimaryId)
            return groupPrimaryId;
        if (enforceTmdbNumbering && tmdbPrimaryId is int tmdbId)
            return tmdbId;
        return shokoSeriesId;
    }

    /// <summary>Determines whether the specified episode has explicit custom coordinate overrides configured.</summary>
    /// <param name="episode">The episode to check.</param>
    /// <param name="metadataService">Optional metadata service used to verify that the override line's primary series exists in Shoko.</param>
    /// <returns><c>true</c> if custom coordinates are configured for this episode; otherwise, <c>false</c>.</returns>
    public static bool HasCustomCoords(IEpisode episode, IMetadataService? metadataService = null) =>
        episode is IShokoEpisode { Series: { AnidbAnimeID: > 0 } shokoSeries } && GetCustomCoords(shokoSeries.AnidbAnimeID, episode.Type, episode.EpisodeNumber, metadataService).HasValue;

    #endregion
}
