using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: ReadyWatchOutcomeTests
/// PURPOSE: Verifies the after-alert price measurement, that missing bars stay missing, and that only finished sessions
/// are measured and saved once.
/// WHEN CALLED: By xUnit. Synthetic test data only.
/// </summary>
public sealed class ReadyWatchOutcomeTests
{
    private static DateTimeOffset At(string time) => DateTimeOffset.Parse("2026-12-07T" + time + "Z");

    private static MarketBar Bar(string time, double close, double high, double low) =>
        new("AAA", At(time), close, high, low, close, 100, "Alpaca", "iex", "1m");

    private static ReadyWatchAlert Alert(string time, double? close = 100) =>
        new("2026-12-07", At(time), "AAA", close, null, null, null, null, []);

    /// <summary>PURPOSE: Measurement starts at the next whole minute. WHEN CALLED: By xUnit.</summary>
    [Theory]
    [InlineData("15:00:04", "15:01:00")]
    [InlineData("15:00:00", "15:00:00")]
    public void MeasurementStartsAtTheFirstWholeMinuteAfterTheAlert(string alerted, string expected) =>
        Assert.Equal(At(expected), ReadyOutcomeRules.MeasureFrom(At(alerted)));

    /// <summary>PURPOSE: Regular and early closes. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void SessionCloseFollowsTheCalendar()
    {
        Assert.Equal(At("21:00:00"), ReadyOutcomeRules.SessionCloseUtc("2026-12-07"));
        Assert.Equal(DateTimeOffset.Parse("2026-12-24T18:00:00Z"), ReadyOutcomeRules.SessionCloseUtc("2026-12-24"));
        Assert.Null(ReadyOutcomeRules.SessionCloseUtc("2026-12-05"));
    }

    /// <summary>PURPOSE: Exact bars only; the bar before the alert never counts. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void HorizonsUseExactBarsAndMissingStaysMissing()
    {
        var bars = new[]
        {
            Bar("15:00:00", 100, 150, 50),
            Bar("15:05:00", 101, 102, 99),
            Bar("15:16:00", 90, 91, 89),
            Bar("20:59:00", 103, 103, 103)
        };

        var outcome = ReadyOutcomeRules.Measure(Alert("15:00:04"), bars, At("21:00:00"));

        var five = outcome.Horizons.Single(h => h.Label == "5 min");
        Assert.Equal(1.0, five.ChangePct!.Value, 6);
        var fifteen = outcome.Horizons.Single(h => h.Label == "15 min");
        Assert.Null(fifteen.ChangePct);
        Assert.Equal("no bar that minute", fifteen.Missing);
        Assert.Equal(3.0, outcome.Horizons.Single(h => h.Label == ReadyOutcomeRules.CloseLabel).ChangePct!.Value, 6);
        Assert.Equal(2.0, outcome.HighPct!.Value, 6);
        Assert.Equal(-11.0, outcome.LowPct!.Value, 6);
        Assert.Equal(2, outcome.BarsPresent);
        Assert.Equal(60, outcome.BarsPossible);
    }

    /// <summary>PURPOSE: A horizon past the close, or a missing reference, gives no number. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void LateAlertsAndMissingReferencesGiveNoNumbers()
    {
        var late = ReadyOutcomeRules.Measure(Alert("20:50:30"), [Bar("20:55:00", 101, 101, 101)], At("21:00:00"));
        Assert.Equal("after the close", late.Horizons.Single(h => h.Label == "15 min").Missing);
        Assert.Equal(9, late.BarsPossible);

        var unknown = ReadyOutcomeRules.Measure(Alert("15:00:00", null), [Bar("15:04:00", 101, 101, 101)], At("21:00:00"));
        Assert.Null(unknown.Horizons.Single(h => h.Label == "5 min").ChangePct);
        Assert.Null(unknown.HighPct);
        Assert.All(ReadyOutcomeRules.Summarize([unknown]), s => Assert.Equal(0, s.Count));
    }

    /// <summary>PURPOSE: Unfinished sessions wait, failures retry, saved alerts are not requested again. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task ReportMeasuresFinishedSessionsOnce()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-outcomes-").FullName;
        try
        {
            var log = new ReadyWatchStore(Path.Combine(folder, "alerts.jsonl"));
            log.Append(Alert("15:00:00"));
            var calls = 0;
            IReadOnlyList<MarketBar> answer = [];
            var service = new ReadyOutcomeService(log, new ReadyOutcomeStore(Path.Combine(folder, "outcomes.jsonl")),
                (_, _, _, _) => { calls++; return Task.FromResult(answer); });

            var early = await service.GetReportAsync(At("21:10:00"), default);
            Assert.Equal(0, calls);
            Assert.Single(early.Pending);

            var empty = await service.GetReportAsync(At("21:20:00"), default);
            Assert.Empty(empty.Outcomes);
            Assert.Single(empty.Errors);

            answer = [Bar("15:04:00", 101, 101, 101)];
            await service.GetReportAsync(At("21:21:00"), default);
            var again = await service.GetReportAsync(At("21:22:00"), default);

            Assert.Equal(2, calls);
            Assert.Single(again.Outcomes);
            Assert.Equal(1, again.SummaryAlerts);
            Assert.StartsWith("Observe-only", again.SummaryScope);
        }
        finally { Directory.Delete(folder, true); }
    }
}
