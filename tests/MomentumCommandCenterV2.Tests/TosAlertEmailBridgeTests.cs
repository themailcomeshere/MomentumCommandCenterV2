using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: TosAlertEmailBridgeTests
/// PURPOSE: Verifies the TOS alert email bridge: ticker extraction from plausible alert wordings (the real TOS format
/// is not yet confirmed), removal alerts ignored, the custom pattern override, and a poll that adds today's symbols as
/// TOS_EMAIL, skips older emails, marks every email read and records a mailbox error without throwing. All emails and
/// symbols are synthetic test data; no network is used (Alpaca keys are blank, so the follow-up scan is NOT_CONFIGURED).
/// WHEN CALLED: Run by xUnit during the test suite.
/// </summary>
public sealed class TosAlertEmailBridgeTests : IDisposable
{
    // 2026-11-30 (Monday) 10:00 ET = 15:00 UTC.
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 15, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mcc-tos-email-" + Guid.NewGuid().ToString("N"));

    /// <summary>PURPOSE: Deletes the temporary folder. WHEN CALLED: After each test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    /// <summary>PURPOSE: Each supported wording yields the added tickers and no alert/scan words. WHEN CALLED: By xUnit.</summary>
    [Theory]
    [InlineData("Alert: ABCD was added to D - MARKET MOVERS / DISCOVERY", "", "ABCD")]
    [InlineData("thinkorswim alert", "Symbols added to scan D - MARKET MOVERS / DISCOVERY: ABCD, EFGH", "ABCD,EFGH")]
    [InlineData("New symbols: BRK.B, XYZ", "", "BRK.B,XYZ")]
    [InlineData("Scan alert", "ANET has been added to your scan results.", "ANET")]
    // Real TOS subject format, first seen in the operator's mailbox 2026-11-30 10:34 AZ.
    [InlineData("Alert: New symbols: ADTN, AI, CVNA, GDS were added to Scan D - MARKET MOVERS / DISCOVERY", "", "ADTN,AI,CVNA,GDS")]
    // The TOS scan renamed to "MCC Scan" (2026-12-14) keeps the same subject format.
    [InlineData("Alert: New symbols: AIOK, VOGX were added to MCC Scan", "", "AIOK,VOGX")]
    public void ExtractSymbols_FindsAddedTickers(string subject, string body, string expected)
    {
        Assert.Equal(expected.Split(','), TosAlertEmailParser.ExtractSymbols(subject, body));
    }

    /// <summary>PURPOSE: A removal-only alert and text without a pattern give no symbols. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ExtractSymbols_IgnoresRemovalsAndUnmatchedText()
    {
        Assert.Empty(TosAlertEmailParser.ExtractSymbols("Alert: ABCD was removed from D - MARKET MOVERS", ""));
        Assert.Empty(TosAlertEmailParser.ExtractSymbols("Your weekly statement is ready", "Log in to view it."));
    }

    /// <summary>PURPOSE: A configured pattern with a named group "sym" replaces the built-in patterns. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ExtractSymbols_UsesCustomPattern()
    {
        Assert.Equal(new[] { "QRST" }, TosAlertEmailParser.ExtractSymbols("[D] +QRST", "", @"\+(?<sym>[A-Z]{1,5})"));
    }

    /// <summary>
    /// PURPOSE: A poll adds today's symbols with source TOS_EMAIL, skips an email from yesterday, marks all read, and a
    /// symbol already listed is not counted again. WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public async Task Process_AddsTodaysSymbols_SkipsOlder_MarksAllSeen()
    {
        var scan = Scan();
        scan.AddSymbol("EFGH", Now, "MANUAL");
        var mailbox = new FakeMailbox(new[]
        {
            new TosAlertEmailMessage("1", Now.AddMinutes(-5), "alerts@example.test", "Alert: ABCD was added to D - MARKET MOVERS / DISCOVERY", ""),
            new TosAlertEmailMessage("2", Now.AddMinutes(-3), "alerts@example.test", "Alert: EFGH was added to D - MARKET MOVERS / DISCOVERY", ""),
            new TosAlertEmailMessage("3", Now.AddDays(-1), "alerts@example.test", "Alert: OLDX was added to D - MARKET MOVERS / DISCOVERY", ""),
            new TosAlertEmailMessage("4", Now.AddMinutes(-1), "alerts@example.test", "Unrelated message", "nothing here"),
        });
        var bridge = new TosAlertEmailBridge(Options(), mailbox, scan, NullLogger<TosAlertEmailBridge>.Instance);

        var added = await bridge.ProcessAsync(Now, CancellationToken.None);

        Assert.Equal(new[] { "ABCD" }, added);
        var list = scan.GetAdded(Now).Symbols;
        Assert.Equal("TOS_EMAIL", list.Single(s => s.Symbol == "ABCD").Source);
        Assert.DoesNotContain(list, s => s.Symbol == "OLDX");
        Assert.Equal(new[] { "1", "2", "3", "4" }, mailbox.Seen.OrderBy(x => x));
        var status = bridge.Status();
        Assert.Null(status.LastError);
        Assert.Contains(status.Recent, e => e.Outcome == "SKIPPED_OLDER_THAN_TODAY");
        Assert.Contains(status.Recent, e => e.Outcome == "NO_SYMBOL_FOUND" && e.Subject == "Unrelated message");
        Assert.DoesNotContain("secret", status.Mailbox);
    }

    /// <summary>PURPOSE: A mailbox failure is recorded as LastError and does not throw. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task Process_RecordsMailboxError()
    {
        var bridge = new TosAlertEmailBridge(Options(), new FakeMailbox(null), Scan(), NullLogger<TosAlertEmailBridge>.Instance);

        var added = await bridge.ProcessAsync(Now, CancellationToken.None);

        Assert.Empty(added);
        Assert.Contains("login refused", bridge.Status().LastError);
    }

    /// <summary>PURPOSE: Without Enabled + login the bridge does nothing. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public async Task Process_NotConfigured_DoesNothing()
    {
        var options = Options() with { Enabled = false };
        var mailbox = new FakeMailbox(Array.Empty<TosAlertEmailMessage>());
        var bridge = new TosAlertEmailBridge(options, mailbox, Scan(), NullLogger<TosAlertEmailBridge>.Instance);

        Assert.Empty(await bridge.ProcessAsync(Now, CancellationToken.None));
        Assert.False(mailbox.Fetched);
        Assert.False(bridge.Status().Configured);
    }

    /// <summary>
    /// PURPOSE: "Already scanned" means the latest run of this session fetched 5m bars for the symbol because a screener
    /// listed it; an operator-only row, a symbol without bars, or another session's run does not count. WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void ScannedByScreeners_NeedsScreenerSourceBarsAndSameSession()
    {
        var today = AutoMomentumScanRules.EasternDate(Now);
        var run = Run(Now.AddMinutes(-1), new[] { "AAA", "OPR" },
            Candidate("AAA", false, "MOST_ACTIVE_VOLUME"), Candidate("OPR", false, AutoMomentumScanService.OperatorAddedSource), Candidate("NOB", false, "TOP_GAINER"));

        Assert.True(AutoMomentumScanService.ScannedByScreeners(run, "aaa", today));
        Assert.False(AutoMomentumScanService.ScannedByScreeners(run, "OPR", today));
        Assert.False(AutoMomentumScanService.ScannedByScreeners(run, "NOB", today));
        Assert.False(AutoMomentumScanService.ScannedByScreeners(run, "AAA", today.AddDays(1)));
        Assert.False(AutoMomentumScanService.ScannedByScreeners(null, "AAA", today));
    }

    /// <summary>
    /// PURPOSE: A full list gives up the oldest evaluated, unflagged email ticker first, then the oldest flagged one;
    /// an email ticker no scan has evaluated yet is kept unless a typed add needs the place; typed symbols are never
    /// chosen. WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void PickReplacement_OldestUnflaggedEvaluatedEmailTickerFirst()
    {
        var list = new List<AutoScanAddedSymbol>
        {
            new("TYPED", Now.AddMinutes(-30), "MANUAL"),
            new("FLAG", Now.AddMinutes(-20), "TOS_EMAIL"),
            new("OLD", Now.AddMinutes(-10), "TOS_EMAIL"),
            new("NEWER", Now.AddMinutes(-8), "TOS_EMAIL"),
            new("UNSEEN", Now.AddMinutes(-1), "TOS_EMAIL"),
        };
        var run = Run(Now.AddMinutes(-5), Array.Empty<string>(),
            Candidate("TYPED", false, "OPERATOR_ADDED"), Candidate("FLAG", true, "OPERATOR_ADDED"),
            Candidate("OLD", false, "OPERATOR_ADDED"), Candidate("NEWER", false, "OPERATOR_ADDED"));

        Assert.Equal("OLD", AutoMomentumScanService.PickReplacement(list, run, Now, false)?.Symbol);
        Assert.Equal("FLAG", AutoMomentumScanService.PickReplacement(list.Where(s => s.Symbol is not "OLD" and not "NEWER").ToList(), run, Now, false)?.Symbol);
        var onlyUnseen = list.Where(s => s.Symbol is "TYPED" or "UNSEEN").ToList();
        Assert.Null(AutoMomentumScanService.PickReplacement(onlyUnseen, run, Now, false));
        Assert.Equal("UNSEEN", AutoMomentumScanService.PickReplacement(onlyUnseen, run, Now, true)?.Symbol);
        Assert.Null(AutoMomentumScanService.PickReplacement(list.Where(s => s.Symbol == "TYPED").ToList(), run, Now, true));
    }

    /// <summary>
    /// PURPOSE: With no scan yet, a full list of email tickers makes the next email ticker wait, while a typed add
    /// still gets in by replacing the oldest email ticker; a list of only typed symbols refuses a typed add. WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void FullList_EmailWaits_TypedReplacesOldestEmail()
    {
        var scan = Scan();
        for (var i = 0; i < AutoMomentumScanService.MaxAddedSymbols; i++)
            Assert.Equal("ADDED", scan.AddFromEmail("E" + (char)('A' + i), Now.AddMinutes(-30 + i)).Outcome);

        Assert.Equal("FULL_WAITING", scan.AddFromEmail("LATE", Now).Outcome);
        Assert.Equal("ALREADY_LISTED", scan.AddFromEmail("EA", Now).Outcome);

        var after = scan.AddSymbol("MINE", Now);
        Assert.Equal(AutoMomentumScanService.MaxAddedSymbols, after.Symbols.Count);
        Assert.DoesNotContain(after.Symbols, s => s.Symbol == "EA");
        Assert.Contains(after.Symbols, s => s.Symbol == "MINE" && s.Source == "MANUAL");

        var typedOnly = Scan(Path.Combine(_dir, "typed"));
        for (var i = 0; i < AutoMomentumScanService.MaxAddedSymbols; i++) typedOnly.AddSymbol("T" + (char)('A' + i), Now);
        Assert.Throws<InvalidOperationException>(() => typedOnly.AddSymbol("ONE", Now));
    }

    /// <summary>PURPOSE: A run with the given bar symbols and candidates. WHEN CALLED: By tests.</summary>
    private static AutoScanRun Run(DateTimeOffset started, IReadOnlyList<string> barSymbols, params AutoScanCandidate[] candidates) =>
        new("COMPLETED", null, started, started.AddSeconds(20), AutoMomentumScanRules.EasternDate(started), true, candidates.Length,
            barSymbols.Count, candidates.Count(c => c.Flagged), "test", Array.Empty<AutoScanSourceStatus>(), candidates, "test", barSymbols);

    /// <summary>PURPOSE: A minimal candidate row (synthetic). WHEN CALLED: By tests.</summary>
    private static AutoScanCandidate Candidate(string symbol, bool flagged, string source) =>
        new(new AutoScanUniverseRow(symbol, 10m, "iex_latest_trade", 1_000_000, 9.5m, "sip_delayed_daily", 5.26m, new[] { source }),
            new AutoScanIndicators(0, null, null, null, null, null, null, null, null, null, null, null, null, null, 0),
            Array.Empty<AutoScanScannerResult>(), Array.Empty<string>(), flagged ? 1 : 0, flagged, false, null);

    /// <summary>PURPOSE: Test options (synthetic login). WHEN CALLED: By tests.</summary>
    private static TosAlertEmailOptions Options() =>
        new(true, "imap.example.test", 993, true, "mcc.alerts@example.test", "secret", "INBOX", null, null, 45, null);

    /// <summary>PURPOSE: Standing symbols are always scanned and use no added-list place. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void StandingSymbols_AreAlwaysScanned_WithoutUsingAddedPlaces()
    {
        var config = new ConfigurationBuilder().Build();
        var scan = new AutoMomentumScanService(new AlpacaAutoScanClient(new HttpClient(), config), null!,
            NullLogger<AutoMomentumScanService>.Instance, _dir, new[] { " vxx ", "VXX", "" });
        var now = new DateTimeOffset(2026, 12, 14, 18, 0, 0, TimeSpan.Zero);

        Assert.Equal(new[] { "VXX" }, scan.AlwaysScanned(now));
        Assert.Empty(scan.GetAdded(now).Symbols);
        scan.AddSymbol("VXX", now);
        scan.AddSymbol("AAPL", now);
        Assert.Equal(new[] { "VXX", "AAPL" }, scan.AlwaysScanned(now));
    }

    /// <summary>PURPOSE: A scan service with blank Alpaca keys (no network) and a temporary folder. WHEN CALLED: By tests.</summary>
    private AutoMomentumScanService Scan(string? dir = null)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MarketData:Alpaca:ApiKey"] = "",
            ["MarketData:Alpaca:ApiSecret"] = ""
        }).Build();
        return new AutoMomentumScanService(new AlpacaAutoScanClient(new HttpClient(), config), null!, NullLogger<AutoMomentumScanService>.Instance, dir ?? _dir);
    }

    /// <summary>
    /// TYPE: FakeMailbox
    /// PURPOSE: In-memory mailbox; null messages makes the fetch fail like a refused login.
    /// WHEN CALLED: By the bridge under test.
    /// </summary>
    private sealed class FakeMailbox(IReadOnlyList<TosAlertEmailMessage>? messages) : ITosAlertMailbox
    {
        /// <summary>Ids marked read.</summary>
        public List<string> Seen { get; } = new();

        /// <summary>True once a fetch was attempted.</summary>
        public bool Fetched { get; private set; }

        /// <summary>PURPOSE: Returns the messages or throws. WHEN CALLED: By the bridge.</summary>
        public Task<IReadOnlyList<TosAlertEmailMessage>> FetchUnreadAsync(CancellationToken ct)
        {
            Fetched = true;
            return messages is null ? throw new InvalidOperationException("login refused") : Task.FromResult(messages);
        }

        /// <summary>PURPOSE: Records the ids. WHEN CALLED: By the bridge.</summary>
        public Task MarkSeenAsync(IReadOnlyList<string> ids, CancellationToken ct) { Seen.AddRange(ids); return Task.CompletedTask; }
    }
}
