using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using MomentumCommandCenterV2.API.BoringOvernight;

namespace MomentumCommandCenterV2.API.Hosting;

/// <summary>
/// PURPOSE: Decide when MCC holds the PC awake: on trading sessions only, from 30 minutes before the open (09:00 ET;
/// 07:00 AZ in standard time) to 60 minutes after the regular close (17:00 ET; 15:00 AZ in standard time), which is
/// the end of the Overnight late buy window. Early closes move the end with the close.
/// WHEN CALLED: By KeepAwakeWorker on each check and by unit tests.
/// </summary>
public static class KeepAwakeRules
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly TimeOnly Start = new(9, 0);

    /// <summary>PURPOSE: True while the PC should be held awake. WHEN CALLED: Each worker check and unit tests.</summary>
    public static bool InWindow(DateTimeOffset nowUtc)
    {
        var eastern = TimeZoneInfo.ConvertTime(nowUtc, Eastern);
        var date = DateOnly.FromDateTime(eastern.DateTime);
        if (!UsEquitiesSessionCalendar.IsTradingSession(date)) return false;
        var time = TimeOnly.FromDateTime(eastern.DateTime);
        var end = UsEquitiesSessionCalendar.GetRegularClose(date).Add(MarketData.MarketSessionClock.LateBuyWindow);
        return time >= Start && time < end;
    }

    /// <summary>
    /// PURPOSE: InWindow, or before a one-off "stay awake until" time set for unattended days (nights included). The
    /// override expires by itself. WHEN CALLED: Each worker check and unit tests.
    /// </summary>
    public static bool ShouldHold(DateTimeOffset nowUtc, DateTimeOffset? continuousUntilUtc) =>
        (continuousUntilUtc is { } until && nowUtc < until) || InWindow(nowUtc);
}

/// <summary>PURPOSE: What the keep-awake worker is doing now. WHEN CALLED: Returned by GET /api/keep-awake.</summary>
public sealed record KeepAwakeSnapshot(bool Enabled, bool Holding, string Message);

/// <summary>PURPOSE: Hold the latest keep-awake status. WHEN CALLED: Written by the worker, read by the endpoint.</summary>
public sealed class KeepAwakeStatus
{
    /// <summary>PURPOSE: The latest status. WHEN CALLED: By GET /api/keep-awake.</summary>
    public KeepAwakeSnapshot Current { get; set; } = new(true, false, "Not checked yet.");
}

/// <summary>
/// PURPOSE: While KeepAwakeRules.InWindow is true, hold a Windows "system required" power request so the PC does not
/// idle-sleep and silence the READY watchers (operator "Yes, build it" 2027-01-02). The display may still turn off.
/// It does not wake a sleeping PC and does not stop sleep from a closed lid or a manual Sleep. No Windows setting is
/// changed; the request ends with the process. Disabled with KeepAwake:Enabled=false.
/// WHEN CALLED: Started by the host at API start-up.
/// </summary>
public sealed class KeepAwakeWorker(KeepAwakeStatus status, IConfiguration configuration, ILogger<KeepAwakeWorker> logger)
    : BackgroundService
{
    private const uint ContextVersion = 0, SimpleString = 1;
    private const int SystemRequired = 1;

    /// <summary>PURPOSE: The check loop (every 30 seconds). WHEN CALLED: By the host.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("KeepAwake:Enabled", true)) { status.Current = new(false, false, "Disabled in configuration."); return; }
        if (!OperatingSystem.IsWindows()) { status.Current = new(false, false, "Windows only."); return; }

        var context = new ReasonContext
        {
            Version = ContextVersion,
            Flags = SimpleString,
            Reason = "MCC is watching for READY alerts during market hours."
        };
        var request = PowerCreateRequest(ref context);
        if (request == new IntPtr(-1))
        {
            status.Current = new(true, false, "Windows refused the power request: " + new Win32Exception().Message);
            logger.LogWarning("Keep-awake unavailable: {Message}", status.Current.Message);
            return;
        }

        DateTimeOffset? until = DateTimeOffset.TryParse(configuration["KeepAwake:ContinuousUntilUtc"],
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
        var holding = false;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var wanted = KeepAwakeRules.ShouldHold(DateTimeOffset.UtcNow, until);
                if (wanted != holding)
                {
                    var ok = wanted ? PowerSetRequest(request, SystemRequired) : PowerClearRequest(request, SystemRequired);
                    if (ok) { holding = wanted; logger.LogInformation("Keep-awake {State}.", wanted ? "on" : "off"); }
                    else logger.LogWarning("Keep-awake change failed: {Message}", new Win32Exception().Message);
                }
                status.Current = new(true, holding, holding
                    ? DateTimeOffset.UtcNow < until
                        ? $"Holding the PC awake, nights included, until {until.Value.UtcDateTime:yyyy-MM-dd HH:mm} UTC."
                        : "Holding the PC awake until 60 minutes after the close."
                    : "Not holding. Runs on trading days from 09:00 ET (07:00 AZ in standard time) to 60 minutes after the close.");
                try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally { CloseHandle(request); }
    }

    /// <summary>PURPOSE: Win32 REASON_CONTEXT, simple-string form. WHEN CALLED: Passed to PowerCreateRequest.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ReasonContext
    {
        public uint Version;
        public uint Flags;
        [MarshalAs(UnmanagedType.LPWStr)] public string Reason;
    }

    /// <summary>PURPOSE: Win32 PowerCreateRequest. WHEN CALLED: Once at worker start.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr PowerCreateRequest(ref ReasonContext context);

    /// <summary>PURPOSE: Win32 PowerSetRequest. WHEN CALLED: When the window opens.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerSetRequest(IntPtr request, int type);

    /// <summary>PURPOSE: Win32 PowerClearRequest. WHEN CALLED: When the window closes.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PowerClearRequest(IntPtr request, int type);

    /// <summary>PURPOSE: Win32 CloseHandle, which also drops the request. WHEN CALLED: At worker stop.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
