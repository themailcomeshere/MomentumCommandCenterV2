using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;

namespace MomentumCommandCenterV2.API.MarketData.AutoScan;

/// <summary>
/// TYPE: TosAlertEmailOptions
/// PURPOSE: Settings for the TOS alert email bridge (section MarketData:TosAlertEmail). The login and password belong
/// in Windows user environment variables only (MarketData__TosAlertEmail__Password), never in appsettings or the
/// repository. FromContains / SubjectContains narrow which unread messages are
/// read; SymbolPattern overrides the built-in ticker patterns (a regex with a named group "sym").
/// WHEN CALLED: Read once at start-up by <see cref="TosAlertEmailOptions.FromConfiguration"/>.
/// </summary>
public sealed record TosAlertEmailOptions(
    bool Enabled,
    string Host,
    int Port,
    bool UseSsl,
    string? Username,
    string? Password,
    string Folder,
    string? FromContains,
    string? SubjectContains,
    int PollSeconds,
    string? SymbolPattern)
{
    /// <summary>True when the bridge is switched on and has a login. WHEN CALLED: By the bridge and the status endpoint.</summary>
    public bool Configured => Enabled && !string.IsNullOrWhiteSpace(Username) && !string.IsNullOrWhiteSpace(Password) && !string.IsNullOrWhiteSpace(Host);

    /// <summary>PURPOSE: Reads MarketData:TosAlertEmail with safe defaults (Gmail IMAP, 45 s, 20–600 s). WHEN CALLED: At start-up.</summary>
    public static TosAlertEmailOptions FromConfiguration(IConfiguration configuration)
    {
        var s = configuration.GetSection("MarketData:TosAlertEmail");
        return new TosAlertEmailOptions(
            s.GetValue("Enabled", false),
            s["Host"] ?? "imap.gmail.com",
            s.GetValue("Port", 993),
            s.GetValue("UseSsl", true),
            s["Username"],
            s["Password"],
            s["Folder"] ?? "INBOX",
            s["FromContains"],
            s["SubjectContains"],
            Math.Clamp(s.GetValue("PollSeconds", 45), 20, 600),
            s["SymbolPattern"]);
    }
}

/// <summary>
/// TYPE: TosAlertEmailMessage
/// PURPOSE: One unread alert email as the bridge sees it: mailbox id, received time, sender, subject and plain text.
/// WHEN CALLED: Returned by <see cref="ITosAlertMailbox.FetchUnreadAsync"/>.
/// </summary>
public sealed record TosAlertEmailMessage(string Id, DateTimeOffset ReceivedUtc, string From, string Subject, string Body);

/// <summary>
/// TYPE: TosAlertEmailEntry
/// PURPOSE: What the bridge did with one email: symbols found, added, already listed or refused, and why. Kept in
/// memory only (last 20) for the 2.a status line; email text is never stored on disk.
/// WHEN CALLED: Created by <see cref="TosAlertEmailBridge.ProcessAsync"/>.
/// </summary>
public sealed record TosAlertEmailEntry(
    DateTimeOffset ReceivedUtc,
    string Subject,
    IReadOnlyList<string> Found,
    IReadOnlyList<string> Added,
    string Outcome,
    IReadOnlyList<string>? Replaced = null,
    int AlreadyScanned = 0,
    int AlreadyListed = 0,
    int Waiting = 0);

/// <summary>
/// TYPE: TosAlertEmailStatus
/// PURPOSE: The bridge's state for the Dashboard: on/configured, last check, last error and recent emails.
/// WHEN CALLED: Returned by GET /api/scanner/tos-alert-email/status.
/// </summary>
public sealed record TosAlertEmailStatus(bool Enabled, bool Configured, string Mailbox, int PollSeconds, DateTimeOffset? LastCheckUtc, string? LastError, IReadOnlyList<TosAlertEmailEntry> Recent, string Note);

/// <summary>
/// TYPE: ITosAlertMailbox
/// PURPOSE: The mailbox the bridge reads (IMAP in production, a fake in tests).
/// WHEN CALLED: By <see cref="TosAlertEmailBridge.ProcessAsync"/> on every poll.
/// </summary>
public interface ITosAlertMailbox
{
    /// <summary>PURPOSE: Unread messages matching the sender/subject filters (at most 50). WHEN CALLED: Every poll.</summary>
    Task<IReadOnlyList<TosAlertEmailMessage>> FetchUnreadAsync(CancellationToken ct);

    /// <summary>PURPOSE: Marks processed messages read so they are handled once. WHEN CALLED: After each poll.</summary>
    Task MarkSeenAsync(IReadOnlyList<string> ids, CancellationToken ct);
}

/// <summary>
/// TYPE: TosAlertEmailParser
/// PURPOSE: Finds the ticker symbols a Thinkorswim scan alert email reports as ADDED. Real TOS subject (operator mailbox,
/// 2026-11-30): "Alert: New symbols: A, B, C were added to Scan D - MARKET MOVERS / DISCOVERY". Also accepts
/// "XYZ was added …", "added to … : XYZ, ABC" and "Symbol(s): XYZ" in the subject or body, in order of appearance, ignores removal-only alerts, and drops alert/scan words. A configured
/// SymbolPattern (named group "sym") replaces these patterns.
/// WHEN CALLED: By <see cref="TosAlertEmailBridge"/> for each email, and by unit tests.
/// </summary>
public static class TosAlertEmailParser
{
    private static readonly Regex Ticker = new(@"^[A-Z]{1,5}(?:[.\-/][A-Z]{1,2})?$", RegexOptions.Compiled);
    private static readonly Regex WasAdded = new(@"\b(?<sym>[A-Z]{1,5}(?:[.\-/][A-Z]{1,2})?)\b\s+(?i:was|were|has\s+been|have\s+been|is)\s+(?i:added)\b", RegexOptions.Compiled);
    private static readonly Regex AddedList = new(@"(?i:added)(?:\s+(?i:to)\s+[^\r\n:]{0,80})?\s*:\s*(?<list>[A-Z][A-Z0-9 ,.\-/]*)", RegexOptions.Compiled);
    private static readonly Regex SymbolList = new(@"(?i:symbols?)\s*:\s*(?<list>[A-Z][A-Z0-9 ,.\-/]*)", RegexOptions.Compiled);
    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "ALERT", "ALERTS", "SCAN", "SCANS", "NEW", "THE", "TO", "AND", "OR", "TOS", "THINKORSWIM", "MARKET", "MOVERS",
        "DISCOVERY", "WATCHLIST", "SYMBOL", "SYMBOLS", "ADDED", "REMOVED", "FROM", "ET", "AM", "PM", "EST", "EDT", "PST", "MST"
    };

    /// <summary>
    /// PURPOSE: Returns the distinct added symbols in order of appearance; empty for a removal-only alert or when no
    /// pattern matches.
    /// WHEN CALLED: For each alert email.
    /// </summary>
    public static IReadOnlyList<string> ExtractSymbols(string? subject, string? body, string? customPattern = null)
    {
        var text = (subject ?? "") + "\n" + (body ?? "");
        if (!Regex.IsMatch(text, @"\badded\b", RegexOptions.IgnoreCase) && Regex.IsMatch(text, @"\bremoved\b", RegexOptions.IgnoreCase))
            return Array.Empty<string>();

        var found = new List<string>();
        void Take(string candidate)
        {
            var s = candidate.Trim().Trim('.', ',', '-', '/').ToUpperInvariant();
            if (s.Length > 0 && Ticker.IsMatch(s) && !Stop.Contains(s) && !found.Contains(s)) found.Add(s);
        }

        if (!string.IsNullOrWhiteSpace(customPattern))
        {
            foreach (Match m in Regex.Matches(text, customPattern, RegexOptions.None, TimeSpan.FromSeconds(1)))
                if (m.Groups["sym"].Success) Take(m.Groups["sym"].Value);
            return found;
        }

        // Candidates from every pattern are ordered by their position in the text, so the real TOS subject
        // "New symbols: A, B, C were added to Scan D …" gives A, B, C (not C first from the "C were added" match).
        var candidates = new List<(int Index, string Value)>();
        foreach (Match m in WasAdded.Matches(text)) candidates.Add((m.Groups["sym"].Index, m.Groups["sym"].Value));
        foreach (var regex in new[] { AddedList, SymbolList })
            foreach (Match m in regex.Matches(text))
            {
                var list = m.Groups["list"];
                foreach (Match part in Regex.Matches(list.Value, @"[^,\s]+"))
                    candidates.Add((list.Index + part.Index, part.Value));
            }
        foreach (var candidate in candidates.OrderBy(c => c.Index)) Take(candidate.Value);
        return found;
    }

    /// <summary>PURPOSE: Crude HTML-to-text for alert emails that have no plain-text part. WHEN CALLED: By the IMAP mailbox.</summary>
    public static string HtmlToText(string? html) =>
        string.IsNullOrEmpty(html) ? "" : System.Net.WebUtility.HtmlDecode(Regex.Replace(Regex.Replace(html, @"<(br|/p|/div|/tr)[^>]*>", "\n", RegexOptions.IgnoreCase), "<[^>]+>", " "));
}

/// <summary>
/// TYPE: ImapTosAlertMailbox
/// PURPOSE: Reads unread messages from the configured IMAP folder with MailKit (TLS on port 993 by default), filtered by
/// FromContains / SubjectContains, and marks processed ones read. One short connection per poll.
/// WHEN CALLED: By <see cref="TosAlertEmailBridge"/> when the bridge is configured.
/// </summary>
public sealed class ImapTosAlertMailbox(TosAlertEmailOptions options) : ITosAlertMailbox
{
    /// <summary>PURPOSE: Connects, searches unread matching messages (newest 50) and returns them. WHEN CALLED: Every poll.</summary>
    public async Task<IReadOnlyList<TosAlertEmailMessage>> FetchUnreadAsync(CancellationToken ct)
    {
        using var client = await ConnectAsync(ct);
        var folder = await OpenAsync(client, FolderAccess.ReadOnly, ct);
        var query = (SearchQuery)SearchQuery.NotSeen;
        if (!string.IsNullOrWhiteSpace(options.FromContains)) query = query.And(SearchQuery.FromContains(options.FromContains));
        if (!string.IsNullOrWhiteSpace(options.SubjectContains)) query = query.And(SearchQuery.SubjectContains(options.SubjectContains));
        var ids = (await folder.SearchAsync(query, ct)).OrderBy(id => id.Id).TakeLast(50).ToList();
        var messages = new List<TosAlertEmailMessage>();
        foreach (var id in ids)
        {
            var m = await folder.GetMessageAsync(id, ct);   // GetMessage does not set \Seen when the folder is read-only
            var body = m.TextBody ?? TosAlertEmailParser.HtmlToText(m.HtmlBody);
            messages.Add(new TosAlertEmailMessage(id.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), m.Date.ToUniversalTime(), m.From.ToString(), m.Subject ?? "", body ?? ""));
        }
        await client.DisconnectAsync(true, ct);
        return messages;
    }

    /// <summary>PURPOSE: Sets \Seen on the processed messages. WHEN CALLED: After each poll.</summary>
    public async Task MarkSeenAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return;
        using var client = await ConnectAsync(ct);
        var folder = await OpenAsync(client, FolderAccess.ReadWrite, ct);
        var uids = ids.Select(i => new UniqueId(uint.Parse(i, System.Globalization.CultureInfo.InvariantCulture))).ToList();
        await folder.AddFlagsAsync(uids, MessageFlags.Seen, true, ct);
        await client.DisconnectAsync(true, ct);
    }

    /// <summary>PURPOSE: Connects and authenticates. WHEN CALLED: By both mailbox operations.</summary>
    private async Task<ImapClient> ConnectAsync(CancellationToken ct)
    {
        var client = new ImapClient { Timeout = 20_000 };
        await client.ConnectAsync(options.Host, options.Port, options.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTlsWhenAvailable, ct);
        await client.AuthenticateAsync(options.Username ?? "", options.Password ?? "", ct);
        return client;
    }

    /// <summary>PURPOSE: Opens the configured folder. WHEN CALLED: By both mailbox operations.</summary>
    private async Task<IMailFolder> OpenAsync(ImapClient client, FolderAccess access, CancellationToken ct)
    {
        var folder = string.Equals(options.Folder, "INBOX", StringComparison.OrdinalIgnoreCase) ? client.Inbox : await client.GetFolderAsync(options.Folder, ct);
        await folder.OpenAsync(access, ct);
        return folder;
    }
}

/// <summary>
/// TYPE: TosAlertEmailBridge
/// PURPOSE: Turns Thinkorswim scan alert emails into 2.a added symbols (source TOS_EMAIL), so scan D finds reach MCC
/// without an import or typing. Only emails received on today's Eastern date are applied; older unread ones are marked
/// read and listed as skipped. After new symbols are added, the automatic scan runs (if its last run is over 30 s old).
/// Discovery only: an added symbol is flagged only by MCC's own scans, never READY by itself.
/// WHEN CALLED: By <see cref="TosAlertEmailWorker"/> every PollSeconds and by POST /api/scanner/tos-alert-email/check-now.
/// </summary>
public sealed class TosAlertEmailBridge(TosAlertEmailOptions options, ITosAlertMailbox mailbox, AutoMomentumScanService scan, ILogger<TosAlertEmailBridge> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusLock = new();
    private readonly List<TosAlertEmailEntry> _recent = new();
    private DateTimeOffset? _lastCheck;
    private string? _lastError;

    /// <summary>PURPOSE: The poll interval for the worker. WHEN CALLED: By the worker.</summary>
    public TosAlertEmailOptions Options => options;

    /// <summary>PURPOSE: Current status (no password, no email body). WHEN CALLED: By the status endpoint.</summary>
    public TosAlertEmailStatus Status()
    {
        lock (_statusLock)
        {
            var mailbox = options.Configured ? MaskUser(options.Username) + " @ " + options.Host + "/" + options.Folder : "not set up";
            return new TosAlertEmailStatus(options.Enabled, options.Configured, mailbox, options.PollSeconds, _lastCheck, _lastError, _recent.ToList(),
                "Reads the TOS subject 'New symbols: … were added to Scan D …'. Skips tickers MCC already scans; when the 25 places are full, the newest replaces the oldest email ticker MCC has evaluated (unflagged first). Typed symbols are never replaced. Only today's emails are applied. Discovery only.");
        }
    }

    /// <summary>
    /// PURPOSE: One poll: read unread alerts, add their symbols to today's 2.a list, mark them read, then scan if
    /// anything was added. Returns the symbols added. Never throws for mailbox errors; they go to LastError.
    /// WHEN CALLED: By the worker and the check-now endpoint.
    /// </summary>
    public async Task<IReadOnlyList<string>> ProcessAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        if (!options.Configured) return Array.Empty<string>();
        if (!await _gate.WaitAsync(0, ct)) return Array.Empty<string>();
        var addedNow = new List<string>();
        try
        {
            var messages = await mailbox.FetchUnreadAsync(ct);
            var today = AutoMomentumScanRules.EasternDate(nowUtc);
            var entries = new List<TosAlertEmailEntry>();
            foreach (var m in messages.OrderBy(x => x.ReceivedUtc))
            {
                var subject = m.Subject.Length > 140 ? m.Subject[..140] + "…" : m.Subject;
                if (AutoMomentumScanRules.EasternDate(m.ReceivedUtc) != today)
                {
                    entries.Add(new TosAlertEmailEntry(m.ReceivedUtc, subject, Array.Empty<string>(), Array.Empty<string>(), "SKIPPED_OLDER_THAN_TODAY"));
                    continue;
                }
                var found = TosAlertEmailParser.ExtractSymbols(m.Subject, m.Body, options.SymbolPattern);
                var added = new List<string>();
                var replaced = new List<string>();
                int alreadyScanned = 0, alreadyListed = 0, waiting = 0;
                foreach (var symbol in found)
                {
                    var result = scan.AddFromEmail(symbol, nowUtc);
                    switch (result.Outcome)
                    {
                        case "ADDED":
                            added.Add(symbol); addedNow.Add(symbol);
                            if (result.Replaced is not null) replaced.Add(result.Replaced);
                            break;
                        case "ALREADY_SCANNED": alreadyScanned++; break;
                        case "ALREADY_LISTED": alreadyListed++; break;
                        default: waiting++; break;
                    }
                }
                var outcome = found.Count == 0 ? "NO_SYMBOL_FOUND" : added.Count > 0 ? "OK" : waiting > 0 ? "FULL_WAITING" : "NOTHING_NEW";
                entries.Add(new TosAlertEmailEntry(m.ReceivedUtc, subject, found, added, outcome, replaced, alreadyScanned, alreadyListed, waiting));
            }
            await mailbox.MarkSeenAsync(messages.Select(m => m.Id).ToList(), ct);
            lock (_statusLock)
            {
                _lastCheck = nowUtc;
                _lastError = null;
                _recent.InsertRange(0, entries.AsEnumerable().Reverse());
                if (_recent.Count > 20) _recent.RemoveRange(20, _recent.Count - 20);
            }
            if (addedNow.Count > 0) await scan.RunIfDueAsync(TimeSpan.FromSeconds(30), ct);
            return addedNow;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never log or return the password; MailKit messages do not contain it.
            logger.LogWarning("TOS alert email check failed: {Type}: {Message}", ex.GetType().Name, ex.Message);
            lock (_statusLock) { _lastCheck = nowUtc; _lastError = ex.GetType().Name + ": " + ex.Message; }
            return addedNow;
        }
        finally { _gate.Release(); }
    }

    /// <summary>PURPOSE: Shows only the first two characters of the mailbox user. WHEN CALLED: By Status.</summary>
    private static string MaskUser(string? user)
    {
        if (string.IsNullOrEmpty(user)) return "?";
        var at = user.IndexOf('@');
        var name = at > 0 ? user[..at] : user;
        return (name.Length <= 2 ? name : name[..2] + "…") + (at > 0 ? user[at..] : "");
    }
}

/// <summary>
/// TYPE: TosAlertEmailWorker
/// PURPOSE: Polls the TOS alert mailbox every MarketData:TosAlertEmail:PollSeconds (default 45, 20–600) at any hour, so
/// pre-market alerts are picked up too. Does nothing unless Enabled with a username and password.
/// WHEN CALLED: Started by the host at API start-up.
/// </summary>
public sealed class TosAlertEmailWorker(TosAlertEmailBridge bridge) : BackgroundService
{
    /// <summary>PURPOSE: The polling loop. WHEN CALLED: By the host.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!bridge.Options.Configured) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            await bridge.ProcessAsync(DateTimeOffset.UtcNow, stoppingToken);
            try { await Task.Delay(TimeSpan.FromSeconds(bridge.Options.PollSeconds), stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }
}
