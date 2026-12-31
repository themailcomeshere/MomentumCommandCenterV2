namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: EarningsAttestationStore
/// PURPOSE: Append-only operator confirmations ("I checked; no report between the buy-day close and the sell-day open")
/// for one symbol and buy session (operator decision 2026-12-31, after the Nasdaq calendar stopped answering). Same
/// record, sources, validity and expiry rules as the catalyst sign-off, in its own file. The EARNINGS gate uses it only
/// when the calendar cannot answer; a report the calendar does list still blocks.
/// WHEN CALLED: By POST /api/boring-overnight/earnings-attestations and by BoringOvernightReadyService.
/// </summary>
public sealed class EarningsAttestationStore(string? path = null)
{
    private readonly CatalystAttestationStore _store = new(path
        ?? Environment.GetEnvironmentVariable("MCC_EARNINGS_ATTESTATION_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MomentumCommandCenterV2", "earnings-attestations.jsonl"));

    /// <summary>PURPOSE: Validates and appends one confirmation. WHEN CALLED: POST /api/boring-overnight/earnings-attestations.</summary>
    public Task<CatalystAttestation> AppendAsync(CatalystAttestationInput input, DateTimeOffset nowUtc, CancellationToken ct) =>
        _store.AppendAsync(input, nowUtc, ct);

    /// <summary>PURPOSE: Newest confirmation still valid for this symbol and buy session, or null. WHEN CALLED: Once per READY evaluation.</summary>
    public Task<CatalystAttestation?> GetValidAsync(string symbol, DateOnly buySessionDate, DateTimeOffset nowUtc, CancellationToken ct) =>
        _store.GetValidAsync(symbol, buySessionDate, nowUtc, ct);
}
