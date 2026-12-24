using System.Diagnostics;
using System.Text.Json;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: ReadyWatchReading
/// PURPOSE: What one live assessment says about EXECUTION READY for one symbol. Values come from the assessment as-is;
/// missing values stay null.
/// WHEN CALLED: Built by <see cref="ReadyWatchRules.Read"/>.
/// </summary>
public sealed record ReadyWatchReading(bool Ready, string? EvaluationStatus, string? StateLabel, double? LastClose,
    DateTimeOffset? BarUtc, double? ExtensionAtr, string? Quality, string? Reason, double? ExtendedEntryAtr = null, string? Feed = null);

/// <summary>
/// TYPE: HotExtendedAlert
/// PURPOSE: One HOT · EXTENDED alert (operator request 2026-12-07): every READY condition passed except the 2.00 ATR
/// extension block, and the 2.a Hot score was at or above the setting. It is NOT an EXECUTION READY and never changes
/// one; the decision is the operator's. LastClose is the last completed 1m close: a reference, never a fill.
/// WHEN CALLED: Written by <see cref="ReadyWatchStore"/>; returned by GET /api/market-data/ready-watch.
/// </summary>
public sealed record HotExtendedAlert(string SessionDate, DateTimeOffset AlertedAtUtc, string Symbol, double? LastClose,
    DateTimeOffset? BarUtc, double ExtensionAtr, int HotScore, string? Reason, string? Feed = null);

/// <summary>
/// TYPE: ExtensionWithheldEvent
/// PURPOSE: One moment when every READY condition passed except the 2.00 ATR entry-extension block (the engine's own
/// reason text), whatever the Hot score. Research only (operator "Yes, add it" 2026-12-15): it makes no sound, is never
/// an alert and never changes a READY. HotScore is null when the symbol had no Hot score. LastClose is a reference, never a fill.
/// WHEN CALLED: Written by <see cref="ReadyWatchStore"/>; measured by the after-alert report as kind EXTENSION_WITHHELD.
/// </summary>
public sealed record ExtensionWithheldEvent(string SessionDate, DateTimeOffset AlertedAtUtc, string Symbol, double? LastClose,
    DateTimeOffset? BarUtc, double ExtensionAtr, int? HotScore, string? Reason, string? Feed = null);

/// <summary>
/// TYPE: ReadyWatchAlert
/// PURPOSE: One EXECUTION READY the server watcher saw. Feed is the 1m bar feed it was computed from; it is null on
/// rows written before 2026-12-24 and is never filled in afterwards. LastClose is the last completed 1m close: a reference, never a
/// quote or a fill.
/// WHEN CALLED: Written by <see cref="ReadyWatchStore"/>; returned by GET /api/market-data/ready-watch.
/// </summary>
public sealed record ReadyWatchAlert(string SessionDate, DateTimeOffset AlertedAtUtc, string Symbol, double? LastClose,
    DateTimeOffset? BarUtc, double? ExtensionAtr, string? Quality, string? Reason, IReadOnlyList<string> ChaseReasons, string? Feed = null);

/// <summary>
/// TYPE: ReadyWatchSnapshot
/// PURPOSE: The watcher's state for the Dashboard: what it watched last cycle, what it could not, and today's alerts.
/// WHEN CALLED: Returned by GET /api/market-data/ready-watch.
/// </summary>
public sealed record ReadyWatchSnapshot(bool Enabled, bool SoundEnabled, string Status, DateTimeOffset? LastCycleUtc,
    IReadOnlyList<string> Watched, int FlaggedNotWatched, int Errors, string? SoundStatus,
    IReadOnlyList<ReadyWatchAlert> TodayAlerts, string LogPath,
    IReadOnlyList<HotExtendedAlert> TodayHotExtended, int HotExtendedMinHot, bool SoundMuted = false);

/// <summary>
/// TYPE: ReadyWatchRules
/// PURPOSE: Pure rules of the server-side READY watcher (operator "Yes, build it" 2026-12-03, after NBIS had an
/// EXECUTION READY while no Dashboard was assessing it). It uses the Dashboard's own live assessment, so READY means
/// the same thing; it never places or suggests an order.
/// WHEN CALLED: By <see cref="ReadyWatchWorker"/> and unit tests.
/// </summary>
public static partial class ReadyWatchRules
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^Entry conditions met, but 1M is ([\d.]+) ATR from VWAP")]
    private static partial System.Text.RegularExpressions.Regex ExtendedEntryPattern();

    /// <summary>
    /// METHOD: IsSessionOpen
    /// PURPOSE: True from 09:30 ET until that day's regular close on a trading session, so the watcher stops at 13:00 ET
    /// on early-close days instead of assessing after-hours bars.
    /// WHEN CALLED: Once per watcher loop and by unit tests.
    /// </summary>
    public static bool IsSessionOpen(DateTimeOffset nowUtc)
    {
        var date = AutoMomentumScanRules.EasternDate(nowUtc);
        return AutoMomentumScanRules.IsRegularSessionBar(nowUtc)
            && ReadyOutcomeRules.SessionCloseUtc(date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) is { } close
            && nowUtc < close;
    }

    /// <summary>
    /// METHOD: ExtendedEntryAtr
    /// PURPOSE: The 1M distance above VWAP in ATR when the engine says every entry condition passed except the extension
    /// block (its own reason text); null for any other reason. Opening hold and thin coverage are decided earlier by the
    /// engine and give a different reason, so they never match.
    /// WHEN CALLED: By <see cref="Read"/> and unit tests.
    /// </summary>
    public static double? ExtendedEntryAtr(string? reason) =>
        reason is not null && ExtendedEntryPattern().Match(reason) is { Success: true } m &&
        double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var atr) ? atr : null;

    /// <summary>
    /// METHOD: IsHotExtended
    /// PURPOSE: True when the assessment was evaluated, is extended-only (see <see cref="ExtendedEntryAtr"/>), and the
    /// 2.a Hot score is known and at least <paramref name="minHot"/>. A missing Hot score is never hot.
    /// WHEN CALLED: Once per assessed symbol.
    /// </summary>
    public static bool IsHotExtended(ReadyWatchReading reading, int? hotScore, int minHot) =>
        reading is { Ready: false, EvaluationStatus: "EVALUATED", ExtendedEntryAtr: not null } && hotScore is { } h && h >= minHot;

    /// <summary>A symbol that dropped out of READY and returns inside this time does not alert again.</summary>
    public static readonly TimeSpan RepeatSilence = TimeSpan.FromMinutes(5);

    /// <summary>
    /// METHOD: Select
    /// PURPOSE: The flagged, not excluded candidates to assess, in the scan's own rank order, capped.
    /// WHEN CALLED: Once per cycle. Returns none when the scan is not from <paramref name="sessionDate"/>.
    /// </summary>
    public static (IReadOnlyList<AutoScanCandidate> Watch, int NotWatched) Select(AutoScanRun? run, DateOnly sessionDate, int maxSymbols)
    {
        if (run is null || run.SessionDate != sessionDate) return ([], 0);
        var flagged = run.Candidates.Where(c => c.Flagged && !c.Excluded).ToList();
        var watch = flagged.Take(Math.Max(0, maxSymbols)).ToList();
        return (watch, flagged.Count - watch.Count);
    }

    /// <summary>
    /// METHOD: Read
    /// PURPOSE: Reads one assessment (as JSON). READY needs evaluationStatus EVALUATED, decision.entryAllowed true and the
    /// label EXECUTION READY; anything missing is not ready.
    /// WHEN CALLED: Once per assessed symbol.
    /// </summary>
    public static ReadyWatchReading Read(JsonElement assessment)
    {
        static JsonElement? Child(JsonElement? parent, string name) =>
            parent is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;
        static string? Text(JsonElement? e) => e is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
        static double? Number(JsonElement? e) => e is { ValueKind: JsonValueKind.Number } v && v.TryGetDouble(out var d) ? d : null;

        JsonElement? root = assessment;
        var status = Text(Child(root, "evaluationStatus"));
        var decision = Child(root, "decision");
        var one = Child(root, "oneMinute");
        var label = Text(Child(decision, "stateLabel"));
        var ready = status == "EVALUATED" && label == "EXECUTION READY" && Child(decision, "entryAllowed") is { ValueKind: JsonValueKind.True };
        var barText = Text(Child(one, "sourceTimestampUtc"));
        var reason = Text(Child(decision, "reason"));
        return new ReadyWatchReading(ready, status, label, Number(Child(one, "close")),
            DateTimeOffset.TryParse(barText, out var bar) ? bar : null, Number(Child(one, "extensionAtr")),
            Text(Child(Child(root, "opportunityQuality"), "classification")), reason,
            status == "EVALUATED" && !ready ? ExtendedEntryAtr(reason) : null, Text(Child(one, "feed")));
    }

    /// <summary>
    /// METHOD: ShouldAlert
    /// PURPOSE: Alert only on a new READY: not ready on the previous reading, and no alert for the symbol in the last
    /// <see cref="RepeatSilence"/>.
    /// WHEN CALLED: Once per reading.
    /// </summary>
    public static bool ShouldAlert(bool ready, bool wasReady, DateTimeOffset? lastAlertUtc, DateTimeOffset nowUtc) =>
        ready && !wasReady && (lastAlertUtc is null || nowUtc - lastAlertUtc.Value >= RepeatSilence);

    /// <summary>
    /// METHOD: AlertScript
    /// PURPOSE: The PowerShell text that beeps and speaks the alert, with the ticker spelled out. Returns null for a
    /// symbol outside A-Z, 0-9, dot and hyphen (nothing else ever reaches the command line).
    /// WHEN CALLED: By <see cref="WindowsReadyAlertSink"/> and unit tests. silent=true runs the same speech path with no
    /// audio output, to check that it works. When piperDirectory is given (and silent is false) the script first speaks
    /// with the offline Piper voice found there (piper\piper.exe and en_US-lessac-medium.onnx); if either file is missing
    /// or Piper fails, it falls back to the Windows System.Speech voice in the same run, so an alert is never silent.
    /// </summary>
    public static string? AlertScript(IReadOnlyList<string> symbols, bool silent = false, bool hotExtended = false, string? piperDirectory = null)
    {
        if (symbols.Count == 0 || symbols.Any(s => s.Length is < 1 or > 8 || !s.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c is '.' or '-')))
            return null;
        var spoken = (hotExtended ? "Hot but extended. Your call. " : "Execution ready. ") + string.Join(". ", symbols.Select(s => string.Join(" ", s.ToCharArray())));
        var beeps = silent ? "" : hotExtended
            ? "[console]::beep(880,180);[console]::beep(698,180);[console]::beep(554,180);[console]::beep(698,180);"
            : "[console]::beep(880,180);[console]::beep(1175,180);[console]::beep(880,180);[console]::beep(1175,180);";
        var output = silent ? "$v.SetOutputToNull();" : "";
        var piper = "";
        if (!silent && !string.IsNullOrWhiteSpace(piperDirectory))
        {
            // Letters get a full stop so Piper says each one ("N. B. I. S."); the directory is a local path, quote-doubled for a PowerShell string.
            var piperText = (hotExtended ? "Hot but extended. Your call. " : "Execution ready. ") + string.Join(" ", symbols.Select(s => string.Join(" ", s.ToCharArray().Select(c => c == '-' ? "dash" : c == '.' ? "dot" : c + "."))));
            var dir = piperDirectory.Replace("'", "''");
            piper = "$done=$false;$ErrorActionPreference='SilentlyContinue';" +
                    "$exe=Join-Path '" + dir + "' 'piper/piper.exe';$model=Join-Path '" + dir + "' 'en_US-lessac-medium.onnx';" +
                    "if((Test-Path $exe) -and (Test-Path $model)){$wav=Join-Path ([IO.Path]::GetTempPath()) ('mcc-alert-'+[guid]::NewGuid().ToString('N')+'.wav');" +
                    "'" + piperText + "' | & $exe --model $model --output_file $wav 2>$null | Out-Null;" +
                    "if($LASTEXITCODE -eq 0 -and (Test-Path $wav) -and (Get-Item $wav).Length -gt 1000){(New-Object Media.SoundPlayer $wav).PlaySync();$done=$true};" +
                    "Remove-Item $wav -ErrorAction SilentlyContinue};" +
                    "$ErrorActionPreference='Stop';if($done){exit 0};";
        }
        return "$ErrorActionPreference='Stop';" + beeps + piper + "Add-Type -AssemblyName System.Speech;" +
               "$v=New-Object System.Speech.Synthesis.SpeechSynthesizer;" + output + "$v.Speak('" + spoken + "');$v.Dispose()";
    }
}

/// <summary>
/// TYPE: IReadyAlertSink
/// PURPOSE: Makes the audible alert. Separate so tests never make sound.
/// WHEN CALLED: By <see cref="ReadyWatchWorker"/> and the test-sound route.
/// </summary>
public interface IReadyAlertSink
{
    /// <summary>PURPOSE: Sounds the alert; returns a short status ("played" or why not). WHEN CALLED: On a new READY.</summary>
    Task<string> AlertAsync(IReadOnlyList<string> symbols, CancellationToken ct);

    /// <summary>PURPOSE: Sounds the HOT · EXTENDED alert (falling tones, "Hot but extended"); the default is the READY alert. WHEN CALLED: On a new HOT · EXTENDED.</summary>
    Task<string> AlertHotExtendedAsync(IReadOnlyList<string> symbols, CancellationToken ct) => AlertAsync(symbols, ct);
}

/// <summary>
/// TYPE: WindowsReadyAlertSink
/// PURPOSE: Beeps and speaks the ticker through a hidden Windows PowerShell process, so no Dashboard is needed. It works
/// only when MCC runs in the signed-in Windows session (as scripts/MCC.ps1 starts it). Alerts do not overlap.
/// WHEN CALLED: By the watcher and POST /api/market-data/ready-watch/test.
/// </summary>
public sealed class WindowsReadyAlertSink : IReadyAlertSink
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>PURPOSE: Where the offline Piper voice is kept (outside the repository). WHEN CALLED: Per alert; the script falls back to the Windows voice if it is missing.</summary>
    private static readonly string PiperDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "piper");

    /// <summary>PURPOSE: Runs the alert script. WHEN CALLED: Per alert.</summary>
    public Task<string> AlertAsync(IReadOnlyList<string> symbols, CancellationToken ct) => RunAsync(symbols, false, ct);

    /// <summary>PURPOSE: Runs the HOT · EXTENDED alert script. WHEN CALLED: On a new HOT · EXTENDED.</summary>
    public Task<string> AlertHotExtendedAsync(IReadOnlyList<string> symbols, CancellationToken ct) => RunAsync(symbols, true, ct);

    private async Task<string> RunAsync(IReadOnlyList<string> symbols, bool hotExtended, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return "Sound needs Windows.";
        var script = ReadyWatchRules.AlertScript(symbols, hotExtended: hotExtended, piperDirectory: PiperDirectory);
        if (script is null) return "Symbol not valid for a sound alert.";
        await _gate.WaitAsync(ct);
        try
        {
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = false, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardError = true };
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return "Sound failed: PowerShell did not start.";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { process.Kill(); return "Sound failed: timed out."; }
            var text = (await error).Trim();
            return process.ExitCode == 0 ? "played" : "Sound failed: " + (text.Length > 200 ? text[..200] : text);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        { return "Sound failed: " + ex.GetType().Name; }
        finally { _gate.Release(); }
    }
}

/// <summary>
/// TYPE: ReadyWatchStore
/// PURPOSE: Keeps the watcher's last cycle in memory and appends every alert to an append-only JSONL log (default
/// %LOCALAPPDATA%\MomentumCommandCenterV2\ready-watch-log.jsonl, override MCC_READY_WATCH_LOG_PATH).
/// WHEN CALLED: Written by the worker; read by GET /api/market-data/ready-watch.
/// </summary>
public sealed class ReadyWatchStore(string? path = null, string? hotExtendedPath = null, string? extensionWithheldPath = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _lock = new();
    private readonly string _path = path
        ?? Environment.GetEnvironmentVariable("MCC_READY_WATCH_LOG_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "ready-watch-log.jsonl");
    private readonly string _hotPath = hotExtendedPath
        ?? (path is not null ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "hot-extended-log.jsonl")
            : Environment.GetEnvironmentVariable("MCC_HOT_EXTENDED_LOG_PATH")
              ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "hot-extended-log.jsonl"));
    private readonly string _extPath = extensionWithheldPath
        ?? (path is not null ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "extension-withheld-log.jsonl")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MomentumCommandCenterV2", "extension-withheld-log.jsonl"));
    private int _hotMin;
    private bool _enabled = true, _sound = true;
    private bool? _muted;
    private string MutePath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_path))!, "ready-watch-sound-muted.flag");
    private string _status = "Starting.";
    private string? _soundStatus;
    private DateTimeOffset? _lastCycle;
    private IReadOnlyList<string> _watched = [];
    private int _notWatched, _errors;

    /// <summary>
    /// PURPOSE: True when the operator has muted the spoken READY and HOT · EXTENDED alerts from the Dashboard. The mute is a
    /// flag file next to the alert log, so it survives an MCC restart. Alerts are still found and logged; only the voice stops.
    /// WHEN CALLED: By the worker before each alert sound and by the API route.
    /// </summary>
    public bool SoundMuted { get { lock (_lock) return _muted ??= File.Exists(MutePath); } }

    /// <summary>PURPOSE: Mutes or unmutes the spoken alerts and keeps the choice on disk. WHEN CALLED: By POST /api/market-data/ready-watch/sound.</summary>
    public void SetSoundMuted(bool muted)
    {
        lock (_lock)
        {
            if (muted) { Directory.CreateDirectory(Path.GetDirectoryName(MutePath)!); File.WriteAllText(MutePath, "muted" + Environment.NewLine); }
            else if (File.Exists(MutePath)) File.Delete(MutePath);
            _muted = muted;
        }
    }

    /// <summary>PURPOSE: Records settings and a status line. WHEN CALLED: By the worker.</summary>
    public void SetStatus(bool enabled, bool soundEnabled, string status) { lock (_lock) { _enabled = enabled; _sound = soundEnabled; _status = status; } }

    /// <summary>PURPOSE: Records one finished cycle. WHEN CALLED: By the worker.</summary>
    public void SetCycle(DateTimeOffset atUtc, IReadOnlyList<string> watched, int notWatched, int errors, string status)
    { lock (_lock) { _lastCycle = atUtc; _watched = watched; _notWatched = notWatched; _errors = errors; _status = status; } }

    /// <summary>PURPOSE: Records the HOT · EXTENDED setting (0 = off). WHEN CALLED: By the worker at start.</summary>
    public void SetHotExtendedMin(int minHot) { lock (_lock) _hotMin = minHot; }

    /// <summary>PURPOSE: Appends one HOT · EXTENDED alert to its own log (never the READY log). WHEN CALLED: On a new HOT · EXTENDED, before the sound.</summary>
    public void AppendHotExtended(HotExtendedAlert alert)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_hotPath))!);
            File.AppendAllText(_hotPath, JsonSerializer.Serialize(alert, JsonOptions) + Environment.NewLine);
        }
    }

    /// <summary>PURPOSE: Every logged HOT · EXTENDED alert, oldest first; a damaged line is skipped. WHEN CALLED: By the reports.</summary>
    public IReadOnlyList<HotExtendedAlert> ReadAllHotExtended()
    {
        lock (_lock)
        {
            var alerts = new List<HotExtendedAlert>();
            if (File.Exists(_hotPath))
                foreach (var line in File.ReadLines(_hotPath))
                {
                    try { var a = JsonSerializer.Deserialize<HotExtendedAlert>(line, JsonOptions); if (a is not null) alerts.Add(a); }
                    catch (JsonException) { /* a damaged line is skipped, never repaired */ }
                }
            return alerts;
        }
    }

    /// <summary>PURPOSE: Appends one extension-withheld event to its own log (never the READY log, never a sound). WHEN CALLED: On a new extension-withheld moment.</summary>
    public void AppendExtensionWithheld(ExtensionWithheldEvent item)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_extPath))!);
            File.AppendAllText(_extPath, JsonSerializer.Serialize(item, JsonOptions) + Environment.NewLine);
        }
    }

    /// <summary>PURPOSE: Every logged extension-withheld event, oldest first; a damaged line is skipped. WHEN CALLED: By the reports.</summary>
    public IReadOnlyList<ExtensionWithheldEvent> ReadAllExtensionWithheld()
    {
        lock (_lock)
        {
            var items = new List<ExtensionWithheldEvent>();
            if (File.Exists(_extPath))
                foreach (var line in File.ReadLines(_extPath))
                {
                    try { var a = JsonSerializer.Deserialize<ExtensionWithheldEvent>(line, JsonOptions); if (a is not null) items.Add(a); }
                    catch (JsonException) { /* a damaged line is skipped, never repaired */ }
                }
            return items;
        }
    }

    /// <summary>PURPOSE: Records what the last sound attempt did. WHEN CALLED: After an alert or a test.</summary>
    public void SetSoundStatus(string status) { lock (_lock) _soundStatus = status; }

    /// <summary>PURPOSE: Appends one alert. WHEN CALLED: On a new READY, before the sound.</summary>
    public void Append(ReadyWatchAlert alert)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            File.AppendAllText(_path, JsonSerializer.Serialize(alert, JsonOptions) + Environment.NewLine);
        }
    }

    /// <summary>PURPOSE: Every logged alert, oldest first; a damaged line is skipped. WHEN CALLED: By the after-alert report.</summary>
    public IReadOnlyList<ReadyWatchAlert> ReadAll()
    {
        lock (_lock)
        {
            var alerts = new List<ReadyWatchAlert>();
            if (File.Exists(_path))
                foreach (var line in File.ReadLines(_path))
                {
                    try { var a = JsonSerializer.Deserialize<ReadyWatchAlert>(line, JsonOptions); if (a is not null) alerts.Add(a); }
                    catch (JsonException) { /* a damaged line is skipped, never repaired */ }
                }
            return alerts;
        }
    }

    /// <summary>PURPOSE: Current state and the alerts for one Eastern date. WHEN CALLED: By the API route.</summary>
    public ReadyWatchSnapshot Snapshot(DateTimeOffset nowUtc)
    {
        var today = AutoMomentumScanRules.EasternDate(nowUtc).ToString("yyyy-MM-dd");
        lock (_lock)
        {
            var alerts = ReadAll().Where(a => a.SessionDate == today).ToList();
            var hot = ReadAllHotExtended().Where(a => a.SessionDate == today).ToList();
            return new ReadyWatchSnapshot(_enabled, _sound, _status, _lastCycle, _watched, _notWatched, _errors, _soundStatus, alerts, _path, hot, _hotMin, _muted ??= File.Exists(MutePath));
        }
    }
}

/// <summary>
/// TYPE: ReadyWatchWorker
/// PURPOSE: During the regular session, every MarketData:ReadyWatch:IntervalSeconds (default 60, minimum 45), assesses the
/// automatic scan's flagged symbols (MarketData:ReadyWatch:MaxSymbols, default 60, maximum 60) with the same live
/// assessment as the Dashboard (which also writes the signal log), records every new EXECUTION READY and sounds a Windows
/// alert (MarketData:ReadyWatch:Sound, default true). No Dashboard is needed. Disabled with
/// MarketData:ReadyWatch:Enabled=false. Decision support only: it never places an order.
/// WHEN CALLED: Started by the host at API start-up.
/// </summary>
public sealed class ReadyWatchWorker(AutoMomentumScanService scan, LiveSymbolAssessmentService assessment, ReadyWatchStore store,
    IReadyAlertSink sink, IConfiguration configuration, ILogger<ReadyWatchWorker> logger) : BackgroundService
{
    private readonly Dictionary<string, (bool WasReady, DateTimeOffset? LastAlert)> _state = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool WasReady, DateTimeOffset? LastAlert)> _hotState = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool WasReady, DateTimeOffset? LastAlert)> _extState = new(StringComparer.OrdinalIgnoreCase);
    private int _hotMin;
    private DateOnly _stateDate;

    /// <summary>PURPOSE: The polling loop. WHEN CALLED: By the host.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sound = configuration.GetValue("MarketData:ReadyWatch:Sound", true);
        if (!configuration.GetValue("MarketData:ReadyWatch:Enabled", true)) { store.SetStatus(false, sound, "Disabled in configuration."); return; }
        var interval = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("MarketData:ReadyWatch:IntervalSeconds", 60), 45, 600));
        var max = Math.Clamp(configuration.GetValue("MarketData:ReadyWatch:MaxSymbols", 60), 1, 60);
        // HOT · EXTENDED (operator request 2026-12-07): minimum 2.a Hot score; 70 is the HOT band. Off with Enabled=false.
        _hotMin = configuration.GetValue("MarketData:ReadyWatch:HotExtended:Enabled", true)
            ? Math.Clamp(configuration.GetValue("MarketData:ReadyWatch:HotExtended:MinHot", 70), 1, 100) : 0;
        store.SetHotExtendedMin(_hotMin);
        store.SetStatus(true, sound, "Waiting for the regular session (09:30-16:00 ET; 07:30-14:00 AZ in standard time).");
        while (!stoppingToken.IsCancellationRequested)
        {
            var started = DateTimeOffset.UtcNow;
            try
            {
                var date = AutoMomentumScanRules.EasternDate(started);
                if (ReadyWatchRules.IsSessionOpen(started))
                    await CycleAsync(date, max, sound, stoppingToken);
                else store.SetStatus(true, sound, "Waiting for the regular session (09:30-16:00 ET; 07:30-14:00 AZ in standard time).");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                store.SetStatus(true, sound, "Last cycle failed: " + ex.GetType().Name + ": " + ex.Message);
                logger.LogWarning(ex, "READY watcher cycle failed.");
            }
            var wait = interval - (DateTimeOffset.UtcNow - started);
            try { await Task.Delay(wait > TimeSpan.FromSeconds(5) ? wait : TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>PURPOSE: Assesses the watched symbols once and alerts on new READY. WHEN CALLED: Each in-session loop.</summary>
    private async Task CycleAsync(DateOnly date, int max, bool sound, CancellationToken ct)
    {
        if (date != _stateDate) { _state.Clear(); _hotState.Clear(); _extState.Clear(); _stateDate = date; }
        var (watch, notWatched) = ReadyWatchRules.Select(scan.Latest, date, max);
        if (watch.Count == 0) { store.SetCycle(DateTimeOffset.UtcNow, [], 0, 0, "No flagged symbols from today's scan yet."); return; }
        var errors = 0;
        var newReady = new List<string>();
        var newHot = new List<string>();
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach (var candidate in watch)
        {
            var symbol = candidate.Universe.Symbol.ToUpperInvariant();
            try
            {
                var reading = ReadyWatchRules.Read(JsonSerializer.SerializeToElement(await assessment.GetAsync(symbol, "Alpaca", ct), options));
                var now = DateTimeOffset.UtcNow;
                var hotScore = candidate.Hot?.Score;
                var hotNow = _hotMin > 0 && ReadyWatchRules.IsHotExtended(reading, hotScore, _hotMin);
                // Research log (operator 2026-12-15): every extension-only moment, any Hot score, silent.
                var extNow = reading is { Ready: false, EvaluationStatus: "EVALUATED", ExtendedEntryAtr: not null };
                var extPrevious = _extState.GetValueOrDefault(symbol);
                var extNew = ReadyWatchRules.ShouldAlert(extNow, extPrevious.WasReady, extPrevious.LastAlert, now);
                _extState[symbol] = (extNow, extNew ? now : extPrevious.LastAlert);
                if (extNew)
                    store.AppendExtensionWithheld(new ExtensionWithheldEvent(date.ToString("yyyy-MM-dd"), now, symbol, reading.LastClose, reading.BarUtc,
                        reading.ExtendedEntryAtr!.Value, hotScore, reading.Reason, reading.Feed));
                var hotPrevious = _hotState.GetValueOrDefault(symbol);
                var hotAlert = ReadyWatchRules.ShouldAlert(hotNow, hotPrevious.WasReady, hotPrevious.LastAlert, now);
                _hotState[symbol] = (hotNow, hotAlert ? now : hotPrevious.LastAlert);
                if (hotAlert)
                {
                    store.AppendHotExtended(new HotExtendedAlert(date.ToString("yyyy-MM-dd"), now, symbol, reading.LastClose, reading.BarUtc,
                        reading.ExtendedEntryAtr!.Value, hotScore!.Value, reading.Reason, reading.Feed));
                    logger.LogInformation("READY watcher: HOT EXTENDED {Symbol} (Hot {Hot}, {Atr} ATR).", symbol, hotScore, reading.ExtendedEntryAtr);
                    newHot.Add(symbol);
                    if (sound && !store.SoundMuted) store.SetSoundStatus(await sink.AlertHotExtendedAsync([symbol], ct));
                }
                var previous = _state.GetValueOrDefault(symbol);
                var alert = ReadyWatchRules.ShouldAlert(reading.Ready, previous.WasReady, previous.LastAlert, now);
                _state[symbol] = (reading.Ready, alert ? now : previous.LastAlert);
                if (!alert) continue;
                store.Append(new ReadyWatchAlert(date.ToString("yyyy-MM-dd"), now, symbol, reading.LastClose, reading.BarUtc,
                    reading.ExtensionAtr, reading.Quality, reading.Reason, candidate.ChaseReasons ?? [], reading.Feed));
                logger.LogInformation("READY watcher: EXECUTION READY {Symbol}.", symbol);
                newReady.Add(symbol);
                // Sound at once: the 1M window lasts about two bars, so it does not wait for the rest of the list.
                if (sound && !store.SoundMuted) store.SetSoundStatus(await sink.AlertAsync([symbol], ct));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException or IOException or ProviderNotConfiguredException && !ct.IsCancellationRequested)
            {
                errors++;
                logger.LogWarning(ex, "READY watcher could not assess {Symbol}.", symbol);
            }
        }
        store.SetCycle(DateTimeOffset.UtcNow, watch.Select(c => c.Universe.Symbol).ToList(), notWatched, errors,
            $"Watching {watch.Count} flagged symbol(s)" + (notWatched > 0 ? $"; {notWatched} more not watched" : "") +
            (errors > 0 ? $"; {errors} could not be assessed" : "") + (newReady.Count > 0 ? "; new READY: " + string.Join(", ", newReady) : "") +
            (newHot.Count > 0 ? "; new HOT · EXTENDED: " + string.Join(", ", newHot) : "") + ".");
    }
}
