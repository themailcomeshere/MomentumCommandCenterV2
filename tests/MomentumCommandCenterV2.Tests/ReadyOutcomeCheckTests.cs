using MomentumCommandCenterV2.API.BoringOvernight;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: ReadyOutcomeCheckTests
/// PURPOSE: Verifies when the automatic Day 2 outcome check runs.
/// WHEN CALLED: By xUnit. Synthetic test data only.
/// </summary>
public sealed class ReadyOutcomeCheckTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-04T12:00:00Z");
    private static readonly DateOnly Latest = new(2026, 12, 3);

    /// <summary>Runs at start-up and after a new window ends, not twice for the same window.</summary>
    [Fact]
    public void RunsAtStartAndOncePerEndedWindow()
    {
        Assert.True(ReadyOutcomeCheckRules.IsDue(Latest, null, null, Now));
        Assert.False(ReadyOutcomeCheckRules.IsDue(Latest, Latest, null, Now));
        Assert.True(ReadyOutcomeCheckRules.IsDue(Latest.AddDays(1), Latest, null, Now));
    }

    /// <summary>After an error it waits before trying again.</summary>
    [Fact]
    public void WaitsAfterAnError()
    {
        Assert.False(ReadyOutcomeCheckRules.IsDue(Latest, null, Now.AddMinutes(-29), Now));
        Assert.True(ReadyOutcomeCheckRules.IsDue(Latest, null, Now.AddMinutes(-30), Now));
    }
}
