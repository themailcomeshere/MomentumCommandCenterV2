using System.Text.Json;
using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: ReadyWatchHotExtendedTests
/// PURPOSE: Verifies the HOT · EXTENDED alert: only an extended-only reading with a high enough Hot score alerts, it has
/// its own log and sound text, and it is measured and reported separately from READY.
/// WHEN CALLED: By xUnit. Synthetic test data only; no sound is made.
/// </summary>
public sealed class ReadyWatchHotExtendedTests
{
    private const string Extended = "Entry conditions met, but 1M is 9.75 ATR from VWAP (entry block 2.00); EXECUTION READY withheld.";

    private static ReadyWatchReading Read(string status, string label, bool allowed, string reason) =>
        ReadyWatchRules.Read(JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            evaluationStatus = status,
            decision = new { stateLabel = label, entryAllowed = allowed, reason },
            oneMinute = new { close = 10.0, extensionAtr = 9.75, sourceTimestampUtc = "2026-12-07T15:00:00+00:00" }
        })).RootElement);

    /// <summary>PURPOSE: Only the engine's extension-only reason gives an ATR. WHEN CALLED: By xUnit.</summary>
    [Theory]
    [InlineData(Extended, 9.75)]
    [InlineData("Entry conditions met, but 1M is 2.00 ATR from VWAP (entry block 2.00); EXECUTION READY withheld.", 2.0)]
    [InlineData("OPENING HOLD: entry conditions met in the first 15 min after the 09:30 ET open; EXECUTION READY withheld until 09:45.", null)]
    [InlineData("Entry conditions met, but 1M coverage is thin (8/15 min); EXECUTION READY withheld.", null)]
    [InlineData("Entry conditions met, but no 1M execution window: x; EXECUTION READY needs a new 1M trigger.", null)]
    [InlineData("5M permission + 1M execution confirmation.", null)]
    [InlineData(null, null)]
    public void ExtendedEntryAtrOnlyForTheExtensionOnlyReason(string? reason, double? expected) =>
        Assert.Equal(expected, ReadyWatchRules.ExtendedEntryAtr(reason));

    /// <summary>PURPOSE: Reading a real-shaped assessment. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ReadCarriesTheExtendedAtrOnlyForEvaluatedNotReadyAssessments()
    {
        Assert.Equal(9.75, Read("EVALUATED", "PREPARE TO BUY", false, Extended).ExtendedEntryAtr);
        Assert.Null(Read("STALE_MARKET_DATA", "PREPARE TO BUY", false, Extended).ExtendedEntryAtr);
        Assert.Null(Read("EVALUATED", "EXECUTION READY", true, Extended).ExtendedEntryAtr);
    }

    /// <summary>PURPOSE: The Hot threshold, and an unknown score is never hot. WHEN CALLED: By xUnit.</summary>
    [Theory]
    [InlineData(70, 70, true)]
    [InlineData(69, 70, false)]
    [InlineData(95, 90, true)]
    [InlineData(null, 70, false)]
    public void HotExtendedNeedsTheHotScoreAtTheSetting(int? hot, int min, bool expected) =>
        Assert.Equal(expected, ReadyWatchRules.IsHotExtended(Read("EVALUATED", "PREPARE TO BUY", false, Extended), hot, min));

    /// <summary>PURPOSE: Not hot-extended when READY, stale, or not extended-only. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ReadyStaleOrOtherwiseWithheldReadingsAreNotHotExtended()
    {
        Assert.False(ReadyWatchRules.IsHotExtended(Read("EVALUATED", "EXECUTION READY", true, "5M permission + 1M execution confirmation."), 99, 70));
        Assert.False(ReadyWatchRules.IsHotExtended(Read("STALE_MARKET_DATA", "PREPARE TO BUY", false, Extended), 99, 70));
        Assert.False(ReadyWatchRules.IsHotExtended(Read("EVALUATED", "PREPARE TO BUY", false, "Entry conditions met, but 1M coverage is thin (8/15 min); EXECUTION READY withheld."), 99, 70));
    }

    /// <summary>PURPOSE: The sound text differs and the ticker rules still apply. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void HotExtendedAlertScriptHasItsOwnWordsAndTones()
    {
        var script = ReadyWatchRules.AlertScript(["AKAM"], hotExtended: true)!;
        Assert.Contains("Hot but extended. Your call.", script);
        Assert.Contains("A K A M", script);
        Assert.Contains("beep(698,180)", script);
        Assert.DoesNotContain("Execution ready", script);
        Assert.Contains("Execution ready.", ReadyWatchRules.AlertScript(["AKAM"])!);
        Assert.Null(ReadyWatchRules.AlertScript(["A';calc;'"], hotExtended: true));
    }

    /// <summary>PURPOSE: Own log, own date filter, damaged lines skipped, never in the READY list. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void StoreKeepsHotExtendedAlertsInTheirOwnLog()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-hot-").FullName;
        try
        {
            var store = new ReadyWatchStore(Path.Combine(folder, "ready.jsonl"));
            var now = DateTimeOffset.Parse("2026-12-07T15:00:00Z");
            store.SetHotExtendedMin(70);
            store.AppendHotExtended(new HotExtendedAlert("2026-12-07", now, "AAA", 10, now, 9.75, 82, "r"));
            store.AppendHotExtended(new HotExtendedAlert("2026-12-04", now.AddDays(-3), "BBB", 10, now, 5, 75, "r"));
            File.AppendAllText(Path.Combine(folder, "hot-extended-log.jsonl"), "not json" + Environment.NewLine);

            var snapshot = store.Snapshot(now);

            Assert.Equal("AAA", Assert.Single(snapshot.TodayHotExtended).Symbol);
            Assert.Equal(70, snapshot.HotExtendedMinHot);
            Assert.Empty(snapshot.TodayAlerts);
            Assert.False(File.Exists(Path.Combine(folder, "ready.jsonl")));
            Assert.Equal(2, store.ReadAllHotExtended().Count);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: Hot-extended alerts are measured with a kind and summarised apart from READY. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task OutcomeReportKeepsHotExtendedApartFromReady()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-hot-out-").FullName;
        try
        {
            var at = DateTimeOffset.Parse("2026-12-07T15:00:04Z");
            var log = new ReadyWatchStore(Path.Combine(folder, "ready.jsonl"));
            log.Append(new ReadyWatchAlert("2026-12-07", at, "AAA", 100, null, null, null, null, []));
            log.AppendHotExtended(new HotExtendedAlert("2026-12-07", at, "AAA", 100, null, 9.75, 82, null));
            IReadOnlyList<MarketBar> bars = [new("AAA", DateTimeOffset.Parse("2026-12-07T15:05:00Z"), 1, 1, 1, 102, 100, "Alpaca", "iex", "1m")];
            var calls = 0;
            var service = new ReadyOutcomeService(log, new ReadyOutcomeStore(Path.Combine(folder, "out.jsonl")),
                (_, _, _, _) => { calls++; return Task.FromResult(bars); });

            var report = await service.GetReportAsync(DateTimeOffset.Parse("2026-12-07T21:30:00Z"), default);

            Assert.Equal(2, report.Outcomes.Count);
            Assert.Equal(1, report.SummaryAlerts);
            Assert.Equal(1, report.HotExtendedAlerts);
            Assert.Equal(2.0, report.HotExtendedSummary!.Single(s => s.Label == "5 min").MedianPct!.Value, 6);
            Assert.Contains(report.Outcomes, o => o.Kind == ReadyOutcomeService.HotExtendedKind);
            Assert.Equal(1, calls);

            await service.GetReportAsync(DateTimeOffset.Parse("2026-12-07T21:31:00Z"), default);
            Assert.Equal(1, calls);
        }
        finally { Directory.Delete(folder, true); }
    }
}
