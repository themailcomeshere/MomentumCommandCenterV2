using MomentumCommandCenterV2.API.MarketData;
using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: ExtensionWithheldTests
/// PURPOSE: Proves the silent research log of moments when only the 2.00 ATR extension block withheld a READY (operator
/// "Yes, add it" 2026-12-15): it round-trips, skips damaged lines, is measured with its own kind, and never enters the
/// READY summary or the observe-only scorecard.
/// WHEN CALLED: By xUnit.
/// </summary>
public sealed class ExtensionWithheldTests
{
    /// <summary>PURPOSE: An event round-trips through the log, a null Hot score survives and a damaged line is skipped. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void StoreRoundTripsEventsAndSkipsDamagedLines()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-ext-").FullName;
        try
        {
            var store = new ReadyWatchStore(Path.Combine(folder, "ready.jsonl"));
            var at = DateTimeOffset.Parse("2026-12-15T14:50:00Z");
            store.AppendExtensionWithheld(new ExtensionWithheldEvent("2026-12-15", at, "BYND", 8.595, null, 2.09, null, "Entry conditions met, but 1M is 2.09 ATR from VWAP"));
            File.AppendAllText(Path.Combine(folder, "extension-withheld-log.jsonl"), "{ not json" + Environment.NewLine);
            store.AppendExtensionWithheld(new ExtensionWithheldEvent("2026-12-15", at.AddMinutes(10), "BYND", 8.9, null, 3.1, 40, null));

            var read = store.ReadAllExtensionWithheld();

            Assert.Equal(2, read.Count);
            Assert.Null(read[0].HotScore);
            Assert.Equal(40, read[1].HotScore);
            Assert.Empty(store.ReadAll());
            Assert.Empty(store.ReadAllHotExtended());
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: The report measures the event with its own kind and keeps it out of the READY summary. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task OutcomeReportKeepsWithheldEventsApartFromReadyAndHot()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-ext-out-").FullName;
        try
        {
            var at = DateTimeOffset.Parse("2026-12-07T15:00:04Z");
            var log = new ReadyWatchStore(Path.Combine(folder, "ready.jsonl"));
            log.Append(new ReadyWatchAlert("2026-12-07", at, "AAA", 100, null, null, null, null, []));
            log.AppendExtensionWithheld(new ExtensionWithheldEvent("2026-12-07", at, "AAA", 100, null, 2.4, null, null));
            IReadOnlyList<MarketBar> bars = [new("AAA", DateTimeOffset.Parse("2026-12-07T15:05:00Z"), 1, 1, 1, 104, 100, "Alpaca", "iex", "1m")];
            var service = new ReadyOutcomeService(log, new ReadyOutcomeStore(Path.Combine(folder, "out.jsonl")),
                (_, _, _, _) => Task.FromResult(bars));

            var report = await service.GetReportAsync(DateTimeOffset.Parse("2026-12-07T21:30:00Z"), default);

            Assert.Equal(2, report.Outcomes.Count);
            Assert.Equal(1, report.SummaryAlerts);
            Assert.Equal(0, report.HotExtendedAlerts);
            Assert.Equal(1, report.ExtensionWithheldEvents);
            Assert.Equal(4.0, report.ExtensionWithheldSummary!.Single(s => s.Label == "5 min").MedianPct!.Value, 6);
            Assert.Contains(report.Outcomes, o => o.Kind == ReadyOutcomeService.ExtensionWithheldKind);
        }
        finally { Directory.Delete(folder, true); }
    }
}
