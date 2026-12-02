using System.Text.Json;

namespace MomentumCommandCenterV2.API.BoringOvernight;

/// <summary>
/// TYPE: OperatorBlockInput
/// PURPOSE: One block event sent by the Dashboard: a symbol was removed from (SET) or returned to (LIFT) the Boring
/// Top 4 because of a catalyst block, a Qualification block/WATCH, or the operator's own "Mark catalyst negative" form.
/// WHEN CALLED: Posted to POST /api/boring-overnight/operator-blocks.
/// </summary>
public sealed record OperatorBlockInput(string? Symbol, string? Action, string? Kind, string? Source, string? BuySessionDate, string? Reason);

/// <summary>
/// TYPE: OperatorBlockEntry
/// PURPOSE: One stored block event with its server time. Research and audit data only; it never changes a READY result.
/// WHEN CALLED: Written by OperatorBlockLogStore.
/// </summary>
public sealed record OperatorBlockEntry(string EntryId, DateTimeOffset LoggedAtUtc, string Symbol, string Action, string Kind,
    string Source, string BuySessionDate, string Reason);

/// <summary>
/// TYPE: OperatorBlockLogStore
/// PURPOSE: Append-only JSONL log of Top 4 block events (operator request 2026-12-02), so blocks and the reasons for them
/// survive a browser reset and can be compared later with Day 2 outcomes. Validation fails closed; nothing is inferred.
/// WHEN CALLED: Written by POST /api/boring-overnight/operator-blocks; read by GET of the same route.
/// </summary>
public sealed class OperatorBlockLogStore(string? path = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] Actions = ["SET", "LIFT"];
    private static readonly string[] Kinds = ["CATALYST", "QUALIFICATION", "OPERATOR_NEGATIVE", "OPERATOR_QUALIFICATION"];
    private static readonly string[] Sources = ["AUTO_READY_CHECK", "OPERATOR_FORM", "OPERATOR_LIFT", "BACKFILL"];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path = path
        ?? Environment.GetEnvironmentVariable("MCC_OPERATOR_BLOCK_LOG_PATH")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MomentumCommandCenterV2", "operator-block-log.jsonl");

    /// <summary>
    /// METHOD: AppendAsync
    /// PURPOSE: Validates and appends one block event.
    /// WHEN CALLED: By POST /api/boring-overnight/operator-blocks. Throws ArgumentException for invalid input.
    /// </summary>
    public async Task<OperatorBlockEntry> AppendAsync(OperatorBlockInput input, DateTimeOffset now, CancellationToken ct)
    {
        var symbol = (input.Symbol ?? "").Trim().ToUpperInvariant();
        if (symbol.Length is < 1 or > 8 || !symbol.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            throw new ArgumentException("symbol must be 1-8 letters, digits, dot, or hyphen.");
        var action = (input.Action ?? "").Trim().ToUpperInvariant();
        if (!Actions.Contains(action)) throw new ArgumentException("action must be SET or LIFT.");
        var kind = (input.Kind ?? "").Trim().ToUpperInvariant();
        if (!Kinds.Contains(kind)) throw new ArgumentException("kind must be one of " + string.Join(", ", Kinds) + ".");
        var source = (input.Source ?? "").Trim().ToUpperInvariant();
        if (!Sources.Contains(source)) throw new ArgumentException("source must be one of " + string.Join(", ", Sources) + ".");
        if (!DateOnly.TryParseExact(input.BuySessionDate, "yyyy-MM-dd", out var buyDate))
            throw new ArgumentException("buySessionDate must be YYYY-MM-DD.");
        var reason = (input.Reason ?? "").Trim();
        if (reason.Length > 600) throw new ArgumentException("reason must be 600 characters or fewer.");
        if (action == "SET" && reason.Length == 0) throw new ArgumentException("a SET event needs a reason.");

        var entry = new OperatorBlockEntry(Guid.NewGuid().ToString("N"), now, symbol, action, kind, source,
            buyDate.ToString("yyyy-MM-dd"), reason);
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            await File.AppendAllTextAsync(_path, JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine, ct);
        }
        finally { _gate.Release(); }
        return entry;
    }

    /// <summary>
    /// METHOD: GetAllAsync
    /// PURPOSE: Returns every logged event in file order, optionally for one buy-session date.
    /// WHEN CALLED: By GET /api/boring-overnight/operator-blocks.
    /// </summary>
    public async Task<IReadOnlyList<OperatorBlockEntry>> GetAllAsync(string? buySessionDate, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!File.Exists(_path)) return Array.Empty<OperatorBlockEntry>();
            return (await File.ReadAllLinesAsync(_path, ct))
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Select(line => JsonSerializer.Deserialize<OperatorBlockEntry>(line, JsonOptions)
                    ?? throw new InvalidDataException("Operator block log contains an empty record."))
                .Where(e => string.IsNullOrWhiteSpace(buySessionDate) || e.BuySessionDate == buySessionDate)
                .ToArray();
        }
        finally { _gate.Release(); }
    }
}
