using ShokoRelay.Helpers;
using Xunit;

namespace ShokoRelay.Tests;

[Collection("RelayStaticState")]
public class MappedTitleAndEligibilityTests
{
    [Theory]
    [InlineData("SHOKO")]
    [InlineData("en")]
    [InlineData("ja")]
    public void CustomGroupTitle_WinsRegardlessOfCollectionLanguage(string language)
    {
        using var settings = new RelayTestSettings(config => config.CollectionTitleLanguage = language);
        var titles = TextHelper.ResolveMappedShowTitlesFromValues(true, "Custom Group Title", "Default Group Title", ("Main Series", "Main Series", "Alt"));
        Assert.Equal("Custom Group Title", titles.DisplayTitle);
    }

    [Fact]
    public void MissingCustomTitle_KeepsMainSeriesTitle()
    {
        using var settings = new RelayTestSettings(config => config.CollectionTitleLanguage = "en");
        var seriesTitles = ("Main Series", "Main Series", "Alt");
        Assert.Equal(seriesTitles, TextHelper.ResolveMappedShowTitlesFromValues(false, "Ignored Group Title", "Ignored Default", seriesTitles));
        Assert.Equal(seriesTitles, TextHelper.ResolveMappedShowTitlesFromValues(true, " ", "", seriesTitles));
        Assert.Equal("Default Group Title", TextHelper.ResolveMappedShowTitlesFromValues(true, null, "Default Group Title", seriesTitles).DisplayTitle);
    }

    [Fact]
    public void MappedCache_SuppressesMovieAndTmdbBypass_OnlyForSuccessfulMaps()
    {
        using var settings = new RelayTestSettings(config =>
        {
            config.Advanced.UseShokoGroupStructure = true;
            config.Advanced.TmdbEpNumbering = true;
        });

        var mapped = GroupMappingHelper.BuildMappings([new(10, 10, 1, 1, [1, 2])]).Maps;
        GroupMappingHelper.InstallTestCache(true, mapped);

        Assert.True(GroupMappingHelper.IsMappedSeriesId(1));
        Assert.True(GroupMappingHelper.IsMappedSeriesId(2));
        Assert.False(GroupMappingHelper.IsMappedSeriesId(3));
    }

    [Fact]
    public void GroupsDisabled_DoesNotTreatCachedIdsAsMapped()
    {
        using var settings = new RelayTestSettings(config => config.Advanced.UseShokoGroupStructure = false);
        GroupMappingHelper.InstallTestCache(false, GroupMappingHelper.BuildMappings([new(10, 10, 1, 1, [1, 2])]).Maps);
        Assert.False(GroupMappingHelper.IsMappedSeriesId(1));
    }
}
