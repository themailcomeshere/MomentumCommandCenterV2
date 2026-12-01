using MomentumCommandCenterV2.API.BoringOvernight;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: BoringOvernightSellWindowCaptureTests
/// PURPOSE: Covers when READY runs the 40-window SIP sell-window capture (fixed 2026-11-30). Synthetic data.
/// WHEN CALLED: By xUnit.
/// </summary>
public class BoringOvernightSellWindowCaptureTests
{
    private static readonly DateOnly Latest = new(2026, 11, 28);

    /// <summary>
    /// The latest window has bars (filled by the 20-pair capture) but older windows are empty: capture runs. The latest
    /// window missing: capture runs. All 40 complete with the latest present: no capture.
    /// WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void CapturesWhenAnyWindowIsIncompleteOrTheLatestIsMissing()
    {
        Assert.True(BoringOvernightReadyService.NeedsSellWindowCapture(History(21, latestObserved: true), Latest));
        Assert.True(BoringOvernightReadyService.NeedsSellWindowCapture(History(40, latestObserved: false), Latest));
        Assert.False(BoringOvernightReadyService.NeedsSellWindowCapture(History(40, latestObserved: true), Latest));
    }

    /// <summary>Builds a history result with the given complete-window count; the latest window has bars or not.</summary>
    private static BoringOvernightSellWindowHistoryResult History(int complete, bool latestObserved)
    {
        var windows = new[]
        {
            new BoringOvernightSellWindowAudit(Latest.AddDays(-1), Latest, DateTimeOffset.UnixEpoch, 10m,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, 780, latestObserved ? 400 : 0, 0,
                Array.Empty<DateTimeOffset>(), null, null, 10.1m, latestObserved)
        };
        return new BoringOvernightSellWindowHistoryResult("TEST", "Alpaca", "sip", DateTimeOffset.UnixEpoch, 40, 780,
            complete, complete == 40, "CONSOLIDATED_SIP", complete == 40, windows,
            Array.Empty<BoringOvernightSellWindowObservation>(), "test");
    }
}
