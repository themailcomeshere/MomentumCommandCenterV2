using System.Text.Json;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: ReadyWatchTests
/// PURPOSE: Verifies the pure rules and the alert log of the server-side READY watcher. No sound is made.
/// WHEN CALLED: By xUnit. Synthetic test data only.
/// </summary>
public sealed class ReadyWatchTests
{
    private static ReadyWatchReading Read(string json) => ReadyWatchRules.Read(JsonDocument.Parse(json).RootElement);

    /// <summary>READY needs an evaluated assessment, entryAllowed true and the EXECUTION READY label.</summary>
    [Theory]
    [InlineData("""{"evaluationStatus":"EVALUATED","decision":{"stateLabel":"EXECUTION READY","entryAllowed":true}}""", true)]
    [InlineData("""{"evaluationStatus":"EVALUATED","decision":{"stateLabel":"PREPARE TO BUY","entryAllowed":false}}""", false)]
    [InlineData("""{"evaluationStatus":"EVALUATED","decision":{"stateLabel":"EXECUTION READY","entryAllowed":false}}""", false)]
    [InlineData("""{"evaluationStatus":"STALE_MARKET_DATA","decision":{"stateLabel":"EXECUTION READY","entryAllowed":true}}""", false)]
    [InlineData("""{"evaluationStatus":"EVALUATED","decision":null}""", false)]
    [InlineData("{}", false)]
    public void Read_ReadyOnlyWhenEvaluatedAndAllowed(string json, bool expected) => Assert.Equal(expected, Read(json).Ready);

    /// <summary>Reference values are read when present and stay null when absent.</summary>
    [Fact]
    public void Read_CarriesReferenceValues()
    {
        var r = Read("""{"evaluationStatus":"EVALUATED","decision":{"stateLabel":"EXECUTION READY","entryAllowed":true,"reason":"why"},"oneMinute":{"close":106.135,"extensionAtr":1.2,"sourceTimestampUtc":"2026-12-03T14:46:00+00:00"},"opportunityQuality":{"classification":"ReadyHigh"}}""");
        Assert.Equal(106.135, r.LastClose);
        Assert.Equal(1.2, r.ExtensionAtr);
        Assert.Equal("ReadyHigh", r.Quality);
        Assert.Equal(DateTimeOffset.Parse("2026-12-03T14:46:00+00:00"), r.BarUtc);
        Assert.Null(Read("{}").LastClose);
    }

    /// <summary>The 1m bar feed is read from the assessment and saved with the alert; older rows stay without one.</summary>
    [Fact]
    public void Feed_IsReadAndSerialized_AndMissingStaysNull()
    {
        Assert.Equal("iex", Read("""{"oneMinute":{"feed":"iex"}}""").Feed);
        Assert.Null(Read("{}").Feed);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var alert = new ReadyWatchAlert("2026-12-28", DateTimeOffset.Parse("2026-12-28T15:00:00Z"), "AAA", 1.0, null, null, null, null, [], "sip");
        Assert.Equal("sip", JsonSerializer.Deserialize<ReadyWatchAlert>(JsonSerializer.Serialize(alert, options), options)!.Feed);
        Assert.Null(JsonSerializer.Deserialize<ReadyWatchAlert>("""{"sessionDate":"2026-12-24","symbol":"AAA","chaseReasons":[]}""", options)!.Feed);
    }

    /// <summary>One alert per new READY; no repeat while it stays ready or inside five minutes.</summary>
    [Fact]
    public void ShouldAlert_OnlyOnNewReady()
    {
        var now = DateTimeOffset.Parse("2026-12-03T15:00:00Z");
        Assert.True(ReadyWatchRules.ShouldAlert(true, false, null, now));
        Assert.False(ReadyWatchRules.ShouldAlert(true, true, null, now));
        Assert.False(ReadyWatchRules.ShouldAlert(false, false, null, now));
        Assert.False(ReadyWatchRules.ShouldAlert(true, false, now.AddMinutes(-4), now));
        Assert.True(ReadyWatchRules.ShouldAlert(true, false, now.AddMinutes(-5), now));
    }

    /// <summary>Only flagged, not excluded symbols from today's scan are watched, in order, up to the cap.</summary>
    [Fact]
    public void Select_TodaysFlaggedNotExcludedCapped()
    {
        static AutoScanCandidate C(string s, bool flagged, bool excluded) =>
            new(new AutoScanUniverseRow(s, 10m, "iex_latest_trade", null, 9m, "sip_delayed_daily", 5m, new[] { "TOP_GAINERS" }), null!, [], [], 0, flagged, excluded, null);
        var day = new DateOnly(2026, 12, 3);
        var at = DateTimeOffset.Parse("2026-12-03T15:00:00Z");
        var run = new AutoScanRun("OK", null, at, at, day, true, 5, 5, 4, "sip", [],
            [C("AAA", true, false), C("BBB", false, false), C("CCC", true, true), C("DDD", true, false), C("EEE", true, false)], "");

        var (watch, notWatched) = ReadyWatchRules.Select(run, day, 2);
        Assert.Equal(new[] { "AAA", "DDD" }, watch.Select(c => c.Universe.Symbol));
        Assert.Equal(1, notWatched);
        Assert.Empty(ReadyWatchRules.Select(run, day.AddDays(1), 5).Watch);
        Assert.Empty(ReadyWatchRules.Select(null, day, 5).Watch);
    }

    /// <summary>The alert script spells the ticker, and refuses anything that is not a plain ticker.</summary>
    [Fact]
    public void AlertScript_SpellsTickerAndRefusesOtherText()
    {
        var script = ReadyWatchRules.AlertScript(["NBIS"]);
        Assert.Contains("Execution ready. N B I S", script);
        Assert.Contains("[console]::beep", script);
        Assert.DoesNotContain("[console]::beep", ReadyWatchRules.AlertScript(["NBIS"], silent: true));
        Assert.Null(ReadyWatchRules.AlertScript(["A';calc;'"]));
        Assert.Null(ReadyWatchRules.AlertScript(["abc"]));
        Assert.Null(ReadyWatchRules.AlertScript([]));
    }

    /// <summary>With a Piper directory the script tries Piper first, spells the ticker with full stops, and still contains the Windows voice as the fallback; silent mode never uses Piper.</summary>
    [Fact]
    public void AlertScript_WithPiperDirectory_TriesPiperThenFallsBackToWindowsVoice()
    {
        var script = ReadyWatchRules.AlertScript(["NBIS"], piperDirectory: @"C:\Users\o'brien\piper")!;
        Assert.Contains("Execution ready. N. B. I. S.", script);
        Assert.Contains("piper/piper.exe", script);
        Assert.Contains("o''brien", script);
        Assert.Contains("System.Speech", script);
        Assert.True(script.IndexOf("piper.exe", StringComparison.Ordinal) < script.IndexOf("System.Speech", StringComparison.Ordinal));
        Assert.DoesNotContain("piper.exe", ReadyWatchRules.AlertScript(["NBIS"], silent: true, piperDirectory: @"C:\piper")!);
        Assert.Null(ReadyWatchRules.AlertScript(["A';calc;'"], piperDirectory: @"C:\piper"));
    }

    /// <summary>Alerts are appended and read back for their own date; damaged lines are skipped.</summary>
    [Fact]
    public void Store_AppendsAndReadsTodaysAlerts()
    {
        var path = Path.Combine(Path.GetTempPath(), "mcc-ready-watch-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var store = new ReadyWatchStore(path);
            var now = DateTimeOffset.Parse("2026-12-03T15:00:00Z");
            store.Append(new ReadyWatchAlert("2026-12-03", now, "AAA", 1.0, now, 0.5, "ReadyHigh", "r", []));
            store.Append(new ReadyWatchAlert("2026-12-02", now.AddDays(-1), "BBB", null, null, null, null, null, []));
            File.AppendAllText(path, "not json" + Environment.NewLine);
            var alerts = store.Snapshot(now).TodayAlerts;
            Assert.Equal("AAA", Assert.Single(alerts).Symbol);
        }
        finally { File.Delete(path); }
    }
}
