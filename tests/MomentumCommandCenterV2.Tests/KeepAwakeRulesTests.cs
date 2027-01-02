using MomentumCommandCenterV2.API.Hosting;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>PURPOSE: Keep-awake window boundaries. WHEN CALLED: By the test runner.</summary>
public sealed class KeepAwakeRulesTests
{
    /// <summary>PURPOSE: Standard time, daylight time, early close, weekend and holiday. WHEN CALLED: By the test runner.</summary>
    [Theory]
    [InlineData("2027-01-04T13:59:00Z", false)] // 08:59 ET
    [InlineData("2027-01-04T14:00:00Z", true)]  // 09:00 ET = 07:00 AZ
    [InlineData("2027-01-04T21:59:00Z", true)]  // 16:59 ET
    [InlineData("2027-01-04T22:00:00Z", false)] // 17:00 ET = 15:00 AZ
    [InlineData("2027-07-06T13:00:00Z", true)]  // daylight time: 09:00 ET
    [InlineData("2027-11-26T18:59:00Z", true)]  // early close 13:00 ET: still held at 13:59
    [InlineData("2027-11-26T19:00:00Z", false)] // 14:00 ET
    [InlineData("2027-01-02T16:00:00Z", false)] // Saturday
    [InlineData("2027-01-01T16:00:00Z", false)] // New Year's Day
    public void InWindow_FollowsTradingSessions(string utc, bool expected) =>
        Assert.Equal(expected, KeepAwakeRules.InWindow(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>PURPOSE: The one-off override holds through a night and then expires. WHEN CALLED: By the test runner.</summary>
    [Fact]
    public void ShouldHold_OverrideCoversNightsThenExpires()
    {
        var until = new DateTimeOffset(2027, 1, 7, 22, 0, 0, TimeSpan.Zero);
        Assert.True(KeepAwakeRules.ShouldHold(new(2027, 1, 5, 7, 0, 0, TimeSpan.Zero), until));
        Assert.False(KeepAwakeRules.ShouldHold(new(2027, 1, 8, 7, 0, 0, TimeSpan.Zero), until));
        Assert.False(KeepAwakeRules.ShouldHold(new(2027, 1, 5, 7, 0, 0, TimeSpan.Zero), null));
    }
}
