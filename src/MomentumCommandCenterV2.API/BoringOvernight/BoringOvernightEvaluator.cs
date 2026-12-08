namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: BoringOvernightEvaluationMode
/// PURPOSE: Which qualification rules apply (operator decision 2026-11-16).
/// Full = original rules (5M permission YES and 5M structure BULLISH required).
/// ReadyFinalHour = READY in the final regular hour: 5M permission/structure are informational notes; only Daily data
/// must be fresh (operator decision 2026-12-02: thin IEX stocks have no recent 1M/5M bars, so absent or stale intraday
/// values are notes, never DATA?; intraday values that ARE present and fresh still apply, e.g. a 1M SELL blocks); the V2 end-of-day "Exit/SELL" (from 15:55 ET) is a note, not a stock signal; the 1M
/// extension is a note, never a warning or a missing input (operator decision 2026-11-30).
/// ReadyLate = READY in the late window (regular close to close + 60 min): only Daily data must be fresh; intraday
/// 1M/5M, extension and volume checks are not evaluated after the close and are shown as notes.
/// WHEN CALLED: Passed to <see cref="BoringOvernightEvaluator.Evaluate"/>.
/// </summary>
public enum BoringOvernightEvaluationMode
{
    Full,
    ReadyFinalHour,
    ReadyLate
}

/// <summary>
/// Evaluates explicit Boring Overnight qualification inputs. It never places orders
/// and never substitutes missing values with estimates.
/// </summary>
public static class BoringOvernightEvaluator
{
    /// <summary>
    /// PURPOSE: Applies the qualification gates for the given mode. Missing required inputs give DATA?, failed hard gates
    /// BLOCKED, cautions WATCH, otherwise READY (eligibility only, never an order).
    /// WHEN CALLED: POST /api/boring-overnight/evaluate (Full), capture history (Full) and the READY evaluator (Ready modes).
    /// </summary>
    public static BoringOvernightEvaluation Evaluate(BoringOvernightEvaluationRequest r, BoringOvernightEvaluationMode mode = BoringOvernightEvaluationMode.Full)
    {
        // Reject malformed numeric payloads before any comparison. NaN bypasses ordinary
        // range comparisons, and Infinity can otherwise accidentally satisfy some gates.
        var invalid = new List<string>();
        if (string.IsNullOrWhiteSpace(r.Symbol) ||
            r.Symbol.Length > 8 ||
            !r.Symbol.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            invalid.Add("symbol");

        var numericInputs = new (string Name, double? Value)[]
        {
            ("price", r.Price),
            ("sma20", r.Sma20),
            ("averageDailyVolume20", r.AverageDailyVolume20),
            ("overnightWinRatePct", r.OvernightWinRatePct),
            ("averageOvernightPct20", r.AverageOvernightPct20),
            ("averageOvernightPct5", r.AverageOvernightPct5),
            ("medianOvernightPct20", r.MedianOvernightPct20),
            ("currentOvernightPct", r.CurrentOvernightPct),
            ("extensionAtr", r.ExtensionAtr),
            ("currentVolumeVsAverage", r.CurrentVolumeVsAverage),
            ("dailyRangePct", r.DailyRangePct),
            ("atrPct", r.AtrPct)
        };
        invalid.AddRange(numericInputs
            .Where(input => input.Value.HasValue && !double.IsFinite(input.Value.Value))
            .Select(input => input.Name + " (non-finite)"));

        if (invalid.Count > 0)
        {
            var invalidReasons = invalid.Select(name => $"Invalid input: {name}.").ToArray();
            var symbol = string.IsNullOrWhiteSpace(r.Symbol) ? "UNKNOWN" : r.Symbol.Trim().ToUpperInvariant();
            return new BoringOvernightEvaluation(symbol, "DATA?", false, invalidReasons,
                Array.Empty<string>(), Array.Empty<string>(), invalid,
                "Invalid input data fails closed. No order was submitted.");
        }

        var missing = new List<string>();
        var blockers = new List<string>();
        var warnings = new List<string>();
        var notes = new List<string>();
        var late = mode == BoringOvernightEvaluationMode.ReadyLate;
        // Daily-only freshness applies to both Ready modes (final hour since 2026-12-02, late window since 2026-11).
        // Final-hour relaxation needs the capture's Daily flag; without it the original strict rules apply.
        var finalHour = mode == BoringOvernightEvaluationMode.ReadyFinalHour && r.DailyDataFresh is not null;
        var dailyOnly = late || finalHour;
        var momentumRequired = mode == BoringOvernightEvaluationMode.Full;

        // Late window: intraday bars stop updating at the regular close, so only the Daily data must be fresh.
        // The final hour uses Daily-only freshness when the capture supplied it; without it the combined flag still applies.
        var dailyFlagUsed = dailyOnly;
        var fresh = dailyOnly ? r.DailyDataFresh ?? r.DataFresh : r.DataFresh;
        if (fresh is null) missing.Add(late ? "dailyDataFresh" : "dataFresh");
        else if (!fresh.Value) blockers.Add(dailyFlagUsed ? "Daily data is stale." : "Market/metric data is stale.");
        if (finalHour && r.DataFresh == false && r.DailyDataFresh == true)
            notes.Add("Intraday 1M/5M bars are stale or absent (thin IEX trading); shown as informational, not a Boring Overnight READY gate.");

        if (r.Excluded is null) missing.Add("excluded");
        else if (r.Excluded.Value) blockers.Add("Symbol is on the excluded list.");

        if (r.Price is null) missing.Add("price");
        else if (r.Price.Value <= 0) blockers.Add("Price is invalid.");
        // Operator decision 2026-11-16: a price of exactly $5.00 passes (data contract: price >= $5.00).
        else if (r.Price.Value < 5) blockers.Add("Price must be at least $5.");

        if (r.Sma20 is null or <= 0) missing.Add("sma20");
        if (r.Price is > 0 && r.Sma20 is > 0 && r.Price.Value <= r.Sma20.Value)
            blockers.Add("Price is not above the 20-day SMA.");

        if (r.AverageDailyVolume20 is null) missing.Add("averageDailyVolume20");
        else if (r.AverageDailyVolume20.Value < 500_000)
            blockers.Add("20-day average daily volume is below 500,000 shares.");

        if (r.OvernightWinRatePct is null) missing.Add("overnightWinRatePct");
        else if (r.OvernightWinRatePct.Value < 60 || r.OvernightWinRatePct.Value > 100)
            blockers.Add("Overnight win rate must be between 60% and 100%.");

        if (r.AverageOvernightPct20 is null) missing.Add("averageOvernightPct20");
        else if (r.AverageOvernightPct20.Value < 0.10)
            blockers.Add("20-day average overnight return is below +0.10%.");

        if (r.AverageOvernightPct5 is null) missing.Add("averageOvernightPct5");
        else if (r.AverageOvernightPct20 is not null &&
                 r.AverageOvernightPct5.Value <= r.AverageOvernightPct20.Value)
            blockers.Add("5-day average overnight return is not strictly greater than the 20-day average.");

        if (r.MedianOvernightPct20 is null) missing.Add("medianOvernightPct20");
        if (r.CurrentOvernightPct is null) missing.Add("currentOvernightPct");

        if (string.IsNullOrWhiteSpace(r.CatalystStatus)) missing.Add("catalystStatus");
        else if (r.CatalystStatus.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase))
            missing.Add("catalyst clearance");
        else if (r.CatalystStatus.Equals("RISK", StringComparison.OrdinalIgnoreCase))
            blockers.Add("Material catalyst/event risk requires rejection or explicit manual review.");

        if (momentumRequired)
        {
            if (r.FiveMinutePermission is null) missing.Add("fiveMinutePermission");
            else if (!r.FiveMinutePermission.Value) blockers.Add("5M permission is NO.");

            if (string.IsNullOrWhiteSpace(r.FiveMinuteStructure)) missing.Add("fiveMinuteStructure");
            else if (!r.FiveMinuteStructure.Equals("BULLISH", StringComparison.OrdinalIgnoreCase))
                blockers.Add("5M structure is not BULLISH.");
        }
        else
        {
            // Operator decision 2026-11-16: intraday momentum permission is not required for a Boring Overnight hold.
            notes.Add(r.FiveMinutePermission switch
            {
                true => "5M permission YES (informational).",
                false => "5M permission NO (informational; not required for Boring Overnight READY).",
                null => late ? "5M permission not evaluated after the regular close (informational)." : "5M permission unavailable (informational)."
            });
            notes.Add(string.IsNullOrWhiteSpace(r.FiveMinuteStructure)
                ? "5M structure unavailable (informational)."
                : $"5M structure {r.FiveMinuteStructure} (informational).");
        }

        if (string.IsNullOrWhiteSpace(r.OneMinuteState))
        {
            if (late) notes.Add("1M state not evaluated after the regular close.");
            else if (finalHour) notes.Add("1M state unavailable (no fresh IEX 1M bar; informational).");
            else missing.Add("oneMinuteState");
        }
        else if (!momentumRequired && r.OneMinuteState.StartsWith("Exit", StringComparison.OrdinalIgnoreCase))
            notes.Add("1M shows the V2 end-of-day exit window (from 15:55 ET); that is a clock rule, not a signal about this stock.");
        else if (r.OneMinuteState.Contains("GET OUT", StringComparison.OrdinalIgnoreCase) ||
                 r.OneMinuteState.Contains("SELL", StringComparison.OrdinalIgnoreCase) ||
                 r.OneMinuteState.Contains("BLOCK", StringComparison.OrdinalIgnoreCase))
            blockers.Add("1M state indicates SELL/GET OUT/BLOCK; do not qualify an entry.");

        if (momentumRequired)
        {
            if (r.ExtensionAtr is null) missing.Add("extensionAtr");
            else if (r.ExtensionAtr.Value >= 2.0)
                warnings.Add("1M extension is at or above the 2.0 ATR danger threshold.");
        }
        else
        {
            // Operator decision 2026-11-30: the 1M extension (distance from session VWAP in 1-minute ATR units) is a note
            // for Boring Overnight READY, never a gate. On a quiet afternoon the 1-minute ATR is tiny and the value swings
            // (SBLK 2.80 -> 4.51 ATR in 4 minutes on 2026-11-30), so it said nothing about an overnight hold.
            notes.Add(r.ExtensionAtr switch
            {
                null => late ? "1M extension not evaluated after the regular close." : "1M extension unavailable (informational).",
                >= 2.0 => $"1M extension {r.ExtensionAtr.Value:0.00} ATR, at or above 2.0 (informational; not a Boring Overnight READY gate).",
                _ => $"1M extension {r.ExtensionAtr.Value:0.00} ATR (informational)."
            });
        }

        if (r.CurrentVolumeVsAverage is null)
        {
            if (late) notes.Add("Intraday relative volume not evaluated after the regular close.");
            else if (finalHour) notes.Add("Intraday relative volume unavailable (no fresh IEX 5M bar; informational).");
            else missing.Add("currentVolumeVsAverage");
        }
        else if (r.CurrentVolumeVsAverage.Value >= 3.0)
        {
            // Operator decision 2026-12-08: in the READY modes the 3x volume reading is a note, never a gate. The IEX 5M
            // ratio swings within minutes (LPG 2.77 -> 0.53 -> 3.28 on 2026-12-07; 7 of 9 symbol-days with a 3x read were
            // back under 3x the same day). The Full qualification screen keeps the warning.
            const string volumeMessage = "Current volume is at least 3x its reference average; investigate an abnormal session.";
            if (momentumRequired) warnings.Add(volumeMessage);
            else notes.Add(volumeMessage.TrimEnd('.') + " (informational; not a Boring Overnight READY gate).");
        }

        if (r.DailyRangePct is null) missing.Add("dailyRangePct");
        if (r.AtrPct is null) missing.Add("atrPct");
        if (r.DailyRangePct is >= 0 && r.AtrPct is > 0 &&
            r.DailyRangePct.Value > r.AtrPct.Value * 1.5)
            warnings.Add("Current daily range exceeds 1.5x ATR%; investigate unusually large range.");

        if (r.CurrentOvernightPct is >= 3.0)
            warnings.Add("Current overnight move is at or above 3%; treat as too hot.");

        var uniqueMissing = missing.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var uniqueBlockers = blockers.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var uniqueWarnings = warnings.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var status = uniqueMissing.Length > 0 ? "DATA?" :
            uniqueBlockers.Length > 0 ? "BLOCKED" :
            uniqueWarnings.Length > 0 ? "WATCH" : "READY";

        var reasons = new List<string>();
        if (status == "READY")
            reasons.Add("All configured hard gates passed; this is eligibility only, not an order or profitability claim.");
        reasons.AddRange(uniqueBlockers);
        reasons.AddRange(uniqueWarnings);
        reasons.AddRange(uniqueMissing.Select(x => $"Missing/unknown: {x}."));

        return new BoringOvernightEvaluation(r.Symbol.ToUpperInvariant(), status,
            status == "READY", reasons, uniqueBlockers, uniqueWarnings, uniqueMissing,
            "No order was submitted. READY means only that the supplied snapshot passed this version of the qualification rules.",
            notes.Distinct().ToArray(), mode.ToString());
    }
}

/// <summary>Caller-supplied snapshot. Percent fields are percentage points (e.g. 0.5 means 0.5%).</summary>
public sealed record BoringOvernightEvaluationRequest(
    string Symbol,
    bool? DataFresh,
    double? Price,
    double? Sma20,
    double? AverageDailyVolume20,
    double? OvernightWinRatePct,
    double? AverageOvernightPct20,
    double? AverageOvernightPct5,
    double? MedianOvernightPct20,
    double? CurrentOvernightPct,
    bool? Excluded,
    string? CatalystStatus,
    bool? FiveMinutePermission,
    string? FiveMinuteStructure,
    string? OneMinuteState,
    double? ExtensionAtr,
    double? CurrentVolumeVsAverage,
    double? DailyRangePct,
    double? AtrPct,
    bool? DailyDataFresh = null);

public sealed record BoringOvernightEvaluation(
    string Symbol,
    string Status,
    bool Eligible,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> MissingInputs,
    string Disclaimer,
    IReadOnlyList<string>? Notes = null,
    string? Mode = null);
