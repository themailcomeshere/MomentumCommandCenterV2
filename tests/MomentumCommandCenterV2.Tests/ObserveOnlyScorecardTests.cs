using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: ObserveOnlyScorecardTests
/// PURPOSE: The approved observe-only criteria: which alerts are scored and when a criterion is unknown.
/// WHEN CALLED: By xUnit. Synthetic test data only.
/// </summary>
public sealed class ObserveOnlyScorecardTests
{
    private static DateTimeOffset At(string time) => DateTimeOffset.Parse("2026-12-08T" + time + "Z");

    /// <summary>PURPOSE: Builds one outcome with a 60-minute change. WHEN CALLED: By tests.</summary>
    private static AlertOutcome Outcome(string symbol, string time, double? change, string? kind = null) =>
        new("2026-12-08", At(time), symbol, 100, At(time), [new AlertHorizon("60 min", null, change, null)], null, null, 0, 0, "iex", kind);

    private static ReadyWatchAlert Alert(string symbol, string time) =>
        new("2026-12-08", At(time), symbol, 100, At("14:59:00"), null, null, null, []);

    private static MarketBar Spy(string time, double close) => new("SPY", At(time), close, close, close, close, 1, "Alpaca", "iex", "1m");

    /// <summary>PURPOSE: First READY alert per symbol only; SPY is subtracted over the same minutes. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ScoresTheFirstReadyAlertPerSymbolAgainstSpy()
    {
        var outcomes = new[]
        {
            Outcome("AAA", "15:00:00", 1.0), Outcome("AAA", "16:00:00", 9.0), Outcome("BBB", "15:00:00", null),
            Outcome("BBB", "16:00:00", 9.0), Outcome("CCC", "15:00:00", 9.0, ReadyOutcomeService.HotExtendedKind)
        };
        var spy = new Dictionary<string, IReadOnlyList<MarketBar>> { ["2026-12-08"] = [Spy("14:59:00", 100), Spy("15:59:00", 100.4)] };

        var report = ObserveOnlyScorecard.Score(new(["2026-12-08"], 0, 0), outcomes, [Alert("AAA", "15:00:00")], spy);

        var day = Assert.Single(report.Days);
        Assert.Equal(1, day.Alerts);
        Assert.Equal(1.0, day.MedianPct, 6);
        Assert.Equal(0.6, day.MedianMinusSpyPct!.Value, 6);
        Assert.Equal([false, true, true, true, true, null], report.Criteria.Select(c => c.Met));
        Assert.False(report.AllMet);
    }

    /// <summary>PURPOSE: Uncounted sessions score nothing and missing SPY stays unknown. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void UnknownStaysUnknown()
    {
        var none = ObserveOnlyScorecard.Score(new([], 0, 0), [Outcome("AAA", "15:00:00", 1.0)], [], new Dictionary<string, IReadOnlyList<MarketBar>>());
        Assert.Equal(0, none.ScoredAlerts);
        Assert.Null(none.Criteria[1].Met);

        var noSpy = ObserveOnlyScorecard.Score(new(["2026-12-08"], 20, 18), [Outcome("AAA", "15:00:00", 1.0)], [], new Dictionary<string, IReadOnlyList<MarketBar>>());
        Assert.Null(noSpy.Criteria[4].Met);
        Assert.True(noSpy.Criteria[5].Met);
    }
}
