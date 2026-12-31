using MomentumCommandCenterV2.API.BoringOvernight;
using MomentumCommandCenterV2.API.MarketData;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: BoringOvernightReadyTests
/// PURPOSE: Verifies the READY evaluator, catalyst rules, operator sign-off store and shadow-log outcomes against the
/// 2026-11-14 decision record. All inputs are synthetic test data.
/// WHEN CALLED: Run by xUnit during the test suite.
/// </summary>
public sealed class BoringOvernightReadyTests
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    private static readonly DateOnly BuyDay = new(2026, 11, 16);   // Monday
    private static readonly DateOnly SellDay = new(2026, 11, 17);
    private static readonly DateTimeOffset InWindow = Et(BuyDay, 15, 30);

    // ---------- evaluator ----------

    /// <summary>All gates pass inside the window in shadow mode: READY (SHADOW) with limit = latest trade x (1 + target%).</summary>
    [Fact]
    public void AllGatesPassInWindowGivesShadowReadyWithLimitFromLatestTrade()
    {
        var result = BoringOvernightReadyEvaluator.Evaluate(Inputs());

        Assert.Equal("READY", result.Status);
        Assert.Equal("READY (SHADOW — not yet validated)", result.SignalLabel);
        Assert.Equal("shadow", result.EffectiveMode);
        Assert.Equal(50.39m, result.CalculatedLimitSell); // 50.00 x 1.0078 = 50.39
        Assert.Equal(50.00m, result.ReferencePrice);
        Assert.Equal("OPERATOR_ATTESTED", result.CatalystState);
        Assert.All(result.Gates, g => Assert.Equal(BoringOvernightReadyEvaluator.GatePass, g.State));
    }

    /// <summary>Live mode needs at least 10 logged shadow sessions; fewer keeps shadow.</summary>
    [Theory]
    [InlineData(9, "shadow", "READY (SHADOW — not yet validated)")]
    [InlineData(10, "live", "READY — BUY WINDOW OPEN")]
    public void LiveModeRequiresTenLoggedShadowSessions(int sessions, string expectedMode, string expectedLabel)
    {
        var result = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { RequestedMode = "live", LoggedShadowSessions = sessions });
        Assert.Equal(expectedMode, result.EffectiveMode);
        Assert.Equal(expectedLabel, result.SignalLabel);
    }

    /// <summary>Outside the buy window, passing gates report OUTSIDE_BUY_WINDOW, never READY.</summary>
    [Fact]
    public void OutsideWindowIsNeverReady()
    {
        var now = Et(BuyDay, 12, 0);
        var result = BoringOvernightReadyEvaluator.Evaluate(Inputs(now) with { Attestation = Signoff() with { AttestedAtUtc = now.AddHours(-1) } });
        Assert.Equal("OUTSIDE_BUY_WINDOW", result.Status);
        Assert.Contains(result.Gates, g => g.Code == "BUY_WINDOW" && g.State == BoringOvernightReadyEvaluator.GateNotYet);
    }

    /// <summary>A snapshot older than 10 minutes, or none, is DATA?.</summary>
    [Fact]
    public void StaleOrMissingSnapshotIsData()
    {
        var stale = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Snapshot = Snapshot(InWindow.AddMinutes(-11)) });
        var missing = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Snapshot = null });
        Assert.Equal("DATA?", stale.Status);
        Assert.Equal("DATA?", missing.Status);
        Assert.NotEmpty(missing.RequiredActions);
    }

    /// <summary>
    /// Operator decision 2026-12-08: volume at 3.5x its average is a note for Boring Overnight READY, not a gate, so the
    /// card stays READY and shows the note. The Full qualification mode still warns. Synthetic data.
    /// WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void HighVolumeIsANoteNotAGate()
    {
        var snapshot = Snapshot(InWindow.AddMinutes(-2));
        snapshot = snapshot with { EvaluationRequest = snapshot.EvaluationRequest with { CurrentVolumeVsAverage = 3.5 } };
        var result = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Snapshot = snapshot });
        Assert.Equal("READY", result.Status);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("3x"));
        Assert.Contains(result.QualificationNotes!, n => n.Contains("3x") && n.Contains("informational"));

        var full = BoringOvernightEvaluator.Evaluate(snapshot.EvaluationRequest, BoringOvernightEvaluationMode.Full);
        Assert.Contains(full.Warnings, w => w.Contains("3x"));
    }

    /// <summary>
    /// Operator decision 2026-11-30: the 1M extension is a note for Boring Overnight READY. 2.5 ATR (and a missing value)
    /// no longer stops READY; the note shows the value. The Full qualification mode still warns. Synthetic data.
    /// WHEN CALLED: By xUnit.
    /// </summary>
    [Theory]
    [InlineData(2.5, "1M extension 2.50 ATR, at or above 2.0")]
    [InlineData(null, "1M extension unavailable")]
    public void ExtensionIsANoteNotAGate(double? extension, string note)
    {
        var snapshot = Snapshot(InWindow.AddMinutes(-2));
        snapshot = snapshot with { EvaluationRequest = snapshot.EvaluationRequest with { ExtensionAtr = extension } };
        var result = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Snapshot = snapshot });
        Assert.Equal("READY", result.Status);
        Assert.Contains(result.QualificationNotes!, n => n.StartsWith(note, StringComparison.Ordinal));

        var full = BoringOvernightEvaluator.Evaluate(snapshot.EvaluationRequest);
        Assert.NotEqual("READY", full.Status);
    }

    /// <summary>An excluded symbol is BLOCKED; an unreadable exclusion list is DATA?.</summary>
    [Fact]
    public void ExclusionBlocksAndUnreadableListIsData()
    {
        Assert.Equal("BLOCKED", BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Excluded = true }).Status);
        Assert.Equal("DATA?", BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Excluded = null }).Status);
    }

    /// <summary>
    /// A pending binary catalyst (operator list, 2026-11-17) BLOCKS READY with gate PENDING_BINARY_CATALYST and names the
    /// event; an unreadable list is DATA?; no entry passes. Synthetic entry.
    /// </summary>
    [Fact]
    public void PendingBinaryCatalystBlocksAndUnreadableListIsData()
    {
        var entry = new MomentumCommandCenterV2.API.Watchlists.PendingCatalystEntry(
            "TEST", "Phase 3 topline", "Q4 2026", "https://example.test/release", null, InWindow.AddDays(-3));

        var blocked = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { PendingCatalyst = entry });
        Assert.Equal("BLOCKED", blocked.Status);
        var gate = Assert.Single(blocked.Gates, g => g.Code == "PENDING_BINARY_CATALYST");
        Assert.Equal(BoringOvernightReadyEvaluator.GateBlocked, gate.State);
        Assert.Contains("Phase 3 topline", gate.Detail);
        Assert.Contains("Q4 2026", gate.Detail);

        var unreadable = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { PendingCatalystListUnreadable = true });
        Assert.Equal("DATA?", unreadable.Status);

        var clear = BoringOvernightReadyEvaluator.Evaluate(Inputs());
        Assert.Equal(BoringOvernightReadyEvaluator.GatePass, Assert.Single(clear.Gates, g => g.Code == "PENDING_BINARY_CATALYST").State);
    }

    /// <summary>
    /// Operator decision 2026-11-16: without a tested target (walk-forward failed, history incomplete, evidence error) the
    /// untested +0.5% heuristic is applied to the latest trade, READY is allowed and labelled LIMIT UNTESTED.
    /// </summary>
    [Fact]
    public void UntestedSellEvidence_UsesHeuristicAndLabelsIt()
    {
        var walkForwardFail = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { SellLimit = Sell("BLOCKED", null, ("WALK_FORWARD_VALIDATION", false)) });
        var historyMissing = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { SellLimit = Sell("BLOCKED", null, ("HISTORY_40_OF_40", false)) });
        var evidenceError = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { SellLimit = null, SellLimitError = "HttpRequestException: test" });

        foreach (var r in new[] { walkForwardFail, historyMissing, evidenceError })
        {
            Assert.Equal("READY", r.Status);
            Assert.Equal(50.25m, r.CalculatedLimitSell);            // 50.00 x 1.005
            Assert.Equal(0.5m, r.TargetReturnPct);
            Assert.Equal("UNTESTED_HEURISTIC", r.LimitBasis);
            Assert.Contains("LIMIT UNTESTED", r.SignalLabel);
            Assert.Contains(r.Warnings, w => w.Contains("UNTESTED", StringComparison.Ordinal));
        }
        Assert.Contains("WALK_FORWARD_VALIDATION", walkForwardFail.Gates.Single(g => g.Code == "SELL_LIMIT").Detail);
    }

    /// <summary>A tested target keeps its own basis and label (no UNTESTED).</summary>
    [Fact]
    public void TestedSellEvidence_UsesTestedTarget()
    {
        var r = BoringOvernightReadyEvaluator.Evaluate(Inputs());

        Assert.Equal("READY", r.Status);
        Assert.Equal(50.39m, r.CalculatedLimitSell);                // 50.00 x 1.0078
        Assert.Equal("TESTED_P50", r.LimitBasis);
        Assert.DoesNotContain("UNTESTED", r.SignalLabel);
    }

    /// <summary>Operator decision 2026-11-16: 5M permission NO / structure NOT_BULLISH are notes in READY, not blockers.</summary>
    [Fact]
    public void FiveMinuteMomentum_IsInformationalForReady()
    {
        var at = InWindow;
        var snapshot = Snapshot(at.AddMinutes(-2)) with
        {
            EvaluationRequest = Snapshot(at).EvaluationRequest with { FiveMinutePermission = false, FiveMinuteStructure = "NOT_BULLISH" }
        };
        var r = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Snapshot = snapshot });

        Assert.Equal("READY", r.Status);
        Assert.Contains(r.QualificationNotes!, n => n.Contains("5M permission NO", StringComparison.Ordinal));
        // The Full mode (other screens) keeps the original momentum rule.
        Assert.Equal("BLOCKED", BoringOvernightEvaluator.Evaluate(snapshot.EvaluationRequest with { CatalystStatus = "CLEAR" }).Status);
    }

    /// <summary>
    /// Operator decision 2026-12-02: in the final hour only Daily freshness gates READY. A thin IEX stock with no fresh
    /// 1M/5M bar (all intraday fields null, DataFresh false) is no longer DATA?; stale Daily data still is.
    /// </summary>
    [Fact]
    public void FinalHour_ThinIexStockWithoutIntradayBars_IsReadyWhenDailyIsFresh()
    {
        var at = InWindow;
        EvaluationWith(at, daily: true, out var thin);
        EvaluationWith(at, daily: false, out var staleDaily);

        var ready = BoringOvernightReadyEvaluator.Evaluate(thin);
        Assert.Equal("READY", ready.Status);
        Assert.Contains(ready.QualificationNotes!, n => n.Contains("thin IEX", StringComparison.Ordinal));
        Assert.NotEqual("READY", BoringOvernightReadyEvaluator.Evaluate(staleDaily).Status);
        // The Full mode (other screens) keeps requiring fresh intraday data.
        Assert.Equal("DATA?", BoringOvernightEvaluator.Evaluate(thin.Snapshot!.EvaluationRequest with { CatalystStatus = "CLEAR" }).Status);
    }

    private static void EvaluationWith(DateTimeOffset at, bool daily, out ReadyInputs inputs)
    {
        var snapshot = Snapshot(at.AddMinutes(-2)) with
        {
            EvaluationRequest = Snapshot(at).EvaluationRequest with
            {
                DataFresh = false, DailyDataFresh = daily, FiveMinutePermission = null, FiveMinuteStructure = null,
                OneMinuteState = null, ExtensionAtr = null, CurrentVolumeVsAverage = null
            }
        };
        inputs = Inputs(at) with { Snapshot = snapshot };
    }

    /// <summary>The V2 end-of-day "Exit/SELL" (from 15:55 ET) is a clock rule, not a stock signal; a real SELL still blocks.</summary>
    [Fact]
    public void EndOfDayExit_IsNoteButRealSellBlocks()
    {
        var at = Et(BuyDay, 15, 57);
        Snapshot1M(at, "Exit/SELL", out var eod);
        Snapshot1M(at, "ConfirmedWeakness/SELL", out var weak);

        Assert.Equal("READY", BoringOvernightReadyEvaluator.Evaluate(eod).Status);
        Assert.Equal("BLOCKED", BoringOvernightReadyEvaluator.Evaluate(weak).Status);
    }

    /// <summary>
    /// Late window (close to close + 60 min): Daily freshness only; trade at/below the regular close is READY, but
    /// observe-only (operator decision 2026-11-17): labelled "do not buy", always shadow even with live mode allowed.
    /// </summary>
    [Fact]
    public void LateWindow_TradeAtOrBelowClose_IsReadyButObserveOnly()
    {
        var r = BoringOvernightReadyEvaluator.Evaluate(LateInputs(49.90m, 50.00m) with { RequestedMode = "live", LoggedShadowSessions = 10 });

        Assert.Equal("READY", r.Status);
        Assert.Equal("LATE", r.EntryWindow);
        Assert.StartsWith("READY · LATE — OBSERVE ONLY (do not buy)", r.SignalLabel);
        Assert.Equal("shadow", r.EffectiveMode);
        Assert.Contains(r.RequiredActions, a => a.StartsWith("Do not buy", StringComparison.Ordinal));
        Assert.Contains("OBSERVE ONLY", r.Gates.Single(g => g.Code == "BUY_WINDOW").Detail);
        Assert.Equal(GatePass, r.Gates.Single(g => g.Code == "LATE_ENTRY_PRICE").State);
        Assert.Contains(r.QualificationNotes!, n => n.Contains("after the regular close", StringComparison.Ordinal));
        Assert.Equal(Et(BuyDay, 17, 0), r.LateBuyDeadlineUtc);
    }

    /// <summary>Late window: an after-hours trade above the regular close is WATCH (NOT_READY), never READY.</summary>
    [Fact]
    public void LateWindow_TradeAboveClose_IsWatch()
    {
        var r = BoringOvernightReadyEvaluator.Evaluate(LateInputs(50.20m, 50.00m));

        Assert.Equal("NOT_READY", r.Status);
        Assert.Equal("WATCH — AFTER-HOURS UP 0.40%", r.SignalLabel);
    }

    /// <summary>Late window without a regular-close reference is DATA?.</summary>
    [Fact]
    public void LateWindow_NoCloseReference_IsData()
    {
        var r = BoringOvernightReadyEvaluator.Evaluate(LateInputs(49.90m, null));

        Assert.Equal("DATA?", r.Status);
        Assert.Equal("DATA?", r.Gates.Single(g => g.Code == "LATE_ENTRY_PRICE").State);
    }

    /// <summary>
    /// Late window with no feed trade (the free IEX feed has none after hours): an operator-entered price at/below the
    /// close is READY with a limit on that price; above the close is WATCH; without it the gate is DATA?.
    /// </summary>
    [Fact]
    public void LateWindow_OperatorPrice_IsUsedWhenNoFeedTrade()
    {
        var noTrade = LateInputs(49.90m, 50.00m) with { LiveTradePrice = null, LiveTradeTimestampUtc = null };

        var below = BoringOvernightReadyEvaluator.Evaluate(noTrade with { OperatorPrice = 49.80m });
        var above = BoringOvernightReadyEvaluator.Evaluate(noTrade with { OperatorPrice = 50.30m });
        var none = BoringOvernightReadyEvaluator.Evaluate(noTrade);

        Assert.Equal("READY", below.Status);
        Assert.Equal(50.19m, below.CalculatedLimitSell);              // tested target: 49.80 x 1.0078 = 50.188 -> 50.19
        Assert.Equal("TESTED_P50", below.LimitBasis);
        Assert.Contains("OPERATOR-ENTERED", below.Gates.Single(g => g.Code == "SELL_LIMIT").Detail);
        Assert.Contains(below.Warnings, w => w.Contains("typed in by the operator", StringComparison.Ordinal));
        Assert.Equal("WATCH — AFTER-HOURS UP 0.60%", above.SignalLabel);
        Assert.Equal("DATA?", none.Status);
    }

    /// <summary>An operator price is ignored in the final hour, where the feed has trades.</summary>
    [Fact]
    public void FinalHour_OperatorPrice_IsIgnored()
    {
        var r = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { LiveTradePrice = null, OperatorPrice = 49.00m });

        Assert.Equal("DATA?", r.Status);
        Assert.Null(r.CalculatedLimitSell);
    }

    /// <summary>
    /// Inline review (2026-11-16): unreviewed and UNCERTAIN articles are listed for labelling on the READY card;
    /// articles with a final label are not.
    /// </summary>
    [Fact]
    public void CatalystGate_ListsArticlesToReview()
    {
        var evidence = Evidence(Article("u1", "UNCLASSIFIED"), Article("u2", "MATERIAL"), Article("done", "UNCLASSIFIED"));
        var reviews = new[] { Review("u2", "UNCERTAIN"), Review("done", "NON_MATERIAL") };

        var result = ReadyCatalystGate.Evaluate(evidence, reviews, Signoff(), "TEST", BuyDay, InWindow);

        Assert.Equal("NEEDS_REVIEW", result.State);
        Assert.Equal(new[] { "u1", "u2" }, result.ReviewArticles!.Select(a => a.Id).ToArray());
        Assert.Equal("UNCERTAIN", result.ReviewArticles!.Single(a => a.Id == "u2").CurrentLabel);
        Assert.Equal("https://example.test/u1", result.ReviewArticles![0].Url);
    }

    /// <summary>After close + 60 minutes the window is closed and the buy session moves to the next day.</summary>
    [Fact]
    public void AfterLateDeadline_WindowIsClosed()
    {
        var at = Et(BuyDay, 17, 5);
        var clock = MarketSessionClock.GetSnapshot(at);

        Assert.False(clock.OvernightBuyWindowOpen);
        Assert.False(clock.OvernightLateBuyWindowOpen);
        Assert.Equal(BuyDay.AddDays(1), clock.OvernightBuySessionDate);
    }

    /// <summary>A latest trade older than 2 minutes (or none) cannot be used for the limit: DATA?.</summary>
    [Fact]
    public void StaleLatestTradeIsData()
    {
        var stale = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { LiveTradeTimestampUtc = InWindow.AddMinutes(-3) });
        var none = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { LiveTradePrice = null });
        Assert.Equal("DATA?", stale.Status);
        Assert.Null(stale.CalculatedLimitSell);
        Assert.Equal("DATA?", none.Status);
    }

    // ---------- catalyst gate ----------

    /// <summary>Zero news needs a sign-off; with today's sign-off it passes as OPERATOR_ATTESTED, never CLEAR.</summary>
    [Fact]
    public void ZeroNewsNeedsSignoff()
    {
        var without = ReadyCatalystGate.Evaluate(Evidence(), Array.Empty<CatalystHumanReviewRecord>(), null, "TEST", BuyDay, InWindow);
        var with = ReadyCatalystGate.Evaluate(Evidence(), Array.Empty<CatalystHumanReviewRecord>(), Signoff(), "TEST", BuyDay, InWindow);
        var otherDay = ReadyCatalystGate.Evaluate(Evidence(), Array.Empty<CatalystHumanReviewRecord>(), Signoff() with { BuySessionDate = BuyDay.AddDays(-3) }, "TEST", BuyDay, InWindow);
        Assert.Equal("NEEDS_SIGNOFF", without.State);
        Assert.Contains("UNKNOWN, not CLEAR", without.Detail);
        Assert.Equal("OPERATOR_ATTESTED", with.State);
        Assert.Contains("OPERATOR-ATTESTED", with.Detail);
        Assert.Equal("NEEDS_SIGNOFF", otherDay.State);
    }

    /// <summary>A human MATERIAL_RISK label blocks even with a sign-off.</summary>
    [Fact]
    public void MaterialRiskBlocksDespiteSignoff()
    {
        var result = ReadyCatalystGate.Evaluate(Evidence(Article("a1", "MATERIAL")), new[] { Review("a1", "MATERIAL_RISK") }, Signoff(), "TEST", BuyDay, InWindow);
        Assert.Equal("BLOCKED", result.State);
    }

    /// <summary>
    /// Change label (2026-11-17): an already-labelled article is returned in LabelledArticles with its current label (not
    /// in ReviewArticles), and a newer NON_MATERIAL label replaces an older MATERIAL_RISK so the block lifts. Synthetic data.
    /// </summary>
    [Fact]
    public void LabelledArticlesAreReturnedAndNewestLabelWins()
    {
        var blocked = ReadyCatalystGate.Evaluate(Evidence(Article("a1", "MATERIAL"), Article("a2", "MATERIAL")),
            new[] { Review("a1", "MATERIAL_RISK") }, Signoff(), "TEST", BuyDay, InWindow);
        Assert.Equal("BLOCKED", blocked.State);
        var labelled = Assert.Single(blocked.LabelledArticles!);
        Assert.Equal(("a1", "MATERIAL_RISK"), (labelled.Id, labelled.CurrentLabel));
        Assert.Equal("a2", Assert.Single(blocked.ReviewArticles!).Id);

        var relabelled = ReadyCatalystGate.Evaluate(Evidence(Article("a1", "MATERIAL")),
            new[] { Review("a1", "MATERIAL_RISK", InWindow.AddHours(-2)), Review("a1", "NON_MATERIAL", InWindow.AddHours(-1)) },
            Signoff(), "TEST", BuyDay, InWindow);
        Assert.Equal("OPERATOR_ATTESTED", relabelled.State);
        Assert.Equal("NON_MATERIAL", Assert.Single(relabelled.LabelledArticles!).CurrentLabel);
    }

    /// <summary>MATERIAL_EVENT: earnings/FDA or unknown type block; analyst action / M&amp;A pass with a warning.</summary>
    [Theory]
    [InlineData("EARNINGS_OR_GUIDANCE", "BLOCKED")]
    [InlineData("FDA_OR_CLINICAL", "BLOCKED")]
    [InlineData("", "BLOCKED")]
    [InlineData("ANALYST_ACTION", "OPERATOR_ATTESTED")]
    [InlineData("M_AND_A", "OPERATOR_ATTESTED")]
    public void MaterialEventRulesFollowTheEventType(string category, string expected)
    {
        var categories = string.IsNullOrEmpty(category) ? Array.Empty<string>() : new[] { category };
        var result = ReadyCatalystGate.Evaluate(Evidence(Article("e1", "MATERIAL", categories)), new[] { Review("e1", "MATERIAL_EVENT") }, Signoff(), "TEST", BuyDay, InWindow);
        Assert.Equal(expected, result.State);
        if (expected == "OPERATOR_ATTESTED") Assert.Contains(result.Warnings, w => w.StartsWith("EVENT"));
    }

    /// <summary>Unreviewed articles: risk-phrase blocks, others need review; a NON_MATERIAL review lifts a risk-phrase article.</summary>
    [Fact]
    public void UnreviewedArticlesNeedReviewAndRiskPhraseBlocksUntilReviewed()
    {
        var unreviewedMaterial = ReadyCatalystGate.Evaluate(Evidence(Article("m1", "MATERIAL")), Array.Empty<CatalystHumanReviewRecord>(), Signoff(), "TEST", BuyDay, InWindow);
        var uncertain = ReadyCatalystGate.Evaluate(Evidence(Article("u1", "UNCLASSIFIED")), new[] { Review("u1", "UNCERTAIN") }, Signoff(), "TEST", BuyDay, InWindow);
        var unreviewedRisk = ReadyCatalystGate.Evaluate(Evidence(Article("r1", "RISK")), Array.Empty<CatalystHumanReviewRecord>(), Signoff(), "TEST", BuyDay, InWindow);
        var reviewedRisk = ReadyCatalystGate.Evaluate(Evidence(Article("r1", "RISK")), new[] { Review("r1", "NON_MATERIAL") }, Signoff(), "TEST", BuyDay, InWindow);
        Assert.Equal("NEEDS_REVIEW", unreviewedMaterial.State);
        Assert.Equal("NEEDS_REVIEW", uncertain.State);
        Assert.Equal("BLOCKED", unreviewedRisk.State);
        Assert.Equal("OPERATOR_ATTESTED", reviewedRisk.State);
    }

    /// <summary>The newest review for an article wins; truncated news coverage or missing evidence is DATA?.</summary>
    [Fact]
    public void LatestReviewWinsAndIncompleteCoverageIsData()
    {
        var reviews = new[] { Review("a1", "MATERIAL_RISK", InWindow.AddHours(-3)), Review("a1", "NON_MATERIAL", InWindow.AddHours(-1)) };
        Assert.Equal("OPERATOR_ATTESTED", ReadyCatalystGate.Evaluate(Evidence(Article("a1", "MATERIAL")), reviews, Signoff(), "TEST", BuyDay, InWindow).State);
        Assert.Equal("DATA?", ReadyCatalystGate.Evaluate(Evidence() with { CoverageComplete = false }, Array.Empty<CatalystHumanReviewRecord>(), Signoff(), "TEST", BuyDay, InWindow).State);
        Assert.Equal("DATA?", ReadyCatalystGate.Evaluate(null, Array.Empty<CatalystHumanReviewRecord>(), Signoff(), "TEST", BuyDay, InWindow).State);
    }

    // ---------- sign-off store ----------

    /// <summary>Sign-off validation: at least one known source, OTHER needs a note, only on the buy-session day; expires at the deadline.</summary>
    [Fact]
    public void SignoffValidationAndExpiry()
    {
        Assert.Throws<ArgumentException>(() => CatalystAttestationStore.CreateRecord(new("TEST", Array.Empty<string>(), null), InWindow));
        Assert.Throws<ArgumentException>(() => CatalystAttestationStore.CreateRecord(new("TEST", new[] { "TWITTER" }, null), InWindow));
        Assert.Throws<ArgumentException>(() => CatalystAttestationStore.CreateRecord(new("TEST", new[] { "OTHER" }, null), InWindow));
        Assert.Throws<ArgumentException>(() => CatalystAttestationStore.CreateRecord(new("TEST", new[] { "SEC_EDGAR" }, null), Et(new DateOnly(2026, 11, 14), 12, 0))); // Saturday
        Assert.Throws<ArgumentException>(() => CatalystAttestationStore.CreateRecord(new("TEST", new[] { "SEC_EDGAR" }, null), Et(BuyDay, 17, 5)));  // after the late deadline
        var late = CatalystAttestationStore.CreateRecord(new("TEST", new[] { "SEC_EDGAR" }, null), Et(BuyDay, 16, 5)); // late window: accepted
        Assert.Equal(Et(BuyDay, 17, 0), late.ExpiresAtUtc);

        var record = CatalystAttestationStore.CreateRecord(new("test", new[] { "sec_edgar", "SCHWAB_NEWS" }, null), InWindow);
        Assert.Equal("TEST", record.Symbol);
        Assert.Equal(BuyDay, record.BuySessionDate);
        Assert.Equal(Et(BuyDay, 17, 0), record.ExpiresAtUtc);                     // late deadline (2026-11-16 decision)
        Assert.True(CatalystAttestationStore.IsValidFor(record, "TEST", BuyDay, Et(BuyDay, 16, 59)));
        Assert.False(CatalystAttestationStore.IsValidFor(record, "TEST", BuyDay, Et(BuyDay, 17, 0)));
    }

    /// <summary>The store appends and returns the valid sign-off for the session (temp file).</summary>
    [Fact]
    public async Task SignoffStoreRoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), "mcc-attest-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var store = new CatalystAttestationStore(path);
            await store.AppendAsync(new("TEST", new[] { "COMPANY_IR" }, "checked IR page"), InWindow, CancellationToken.None);
            var valid = await store.GetValidAsync("TEST", BuyDay, InWindow.AddMinutes(1), CancellationToken.None);
            var none = await store.GetValidAsync("TEST", BuyDay, Et(BuyDay, 17, 1), CancellationToken.None);
            Assert.NotNull(valid);
            Assert.Equal("checked IR page", valid!.Note);
            Assert.Null(none);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    /// <summary>
    /// Outside the buy windows, DATA? caused only by session-only inputs (live 1M fields, staleness, no live trade for the
    /// sell limit) reads WAITING FOR BUY WINDOW; a real gap (missing win rate) stays DATA?; BLOCKED keeps priority; inside
    /// the window the same inputs stay DATA?. Status is DATA? in every waiting case. Synthetic data. WHEN CALLED: By xUnit.
    /// </summary>
    [Fact]
    public void WaitingLabelOnlyForSessionOnlyGapsOutsideTheWindow()
    {
        var at = Et(BuyDay, 18, 0);
        var liveGaps = Snapshot(at).EvaluationRequest with { DataFresh = false, OneMinuteState = null, ExtensionAtr = null, CurrentVolumeVsAverage = null };
        ReadyInputs Case(BoringOvernightEvaluationRequest request, DateTimeOffset now) =>
            Inputs(now) with { Snapshot = Snapshot(now.AddMinutes(-2)) with { EvaluationRequest = request }, LiveTradePrice = null, LiveTradeTimestampUtc = null };

        var waiting = BoringOvernightReadyEvaluator.Evaluate(Case(liveGaps, at));
        Assert.Equal("DATA?", waiting.Status);
        Assert.Equal("WAITING FOR BUY WINDOW", waiting.SignalLabel);

        var realGap = BoringOvernightReadyEvaluator.Evaluate(Case(liveGaps with { OvernightWinRatePct = null }, at));
        Assert.Equal("DATA?", realGap.SignalLabel);

        var blocked = BoringOvernightReadyEvaluator.Evaluate(Case(liveGaps, at) with { Excluded = true });
        Assert.Equal("BLOCKED", blocked.SignalLabel);

        var inWindow = BoringOvernightReadyEvaluator.Evaluate(Case(liveGaps, InWindow));
        Assert.Equal("DATA?", inWindow.SignalLabel);
    }

    /// <summary>The READY result carries a display copy of the snapshot's history and Daily inputs (values copied, nulls
    /// kept); without a snapshot there is none. Synthetic snapshot. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void HistorySummaryCopiesSnapshotValues()
    {
        var withHistory = Snapshot(InWindow) with
        {
            HistoricalCompleteness = new BoringOvernightHistoryAudit(20, 20, 19, 1, false, false, "INCOMPLETE")
        };
        var r = BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Snapshot = withHistory });

        Assert.NotNull(r.History);
        Assert.Equal(19, r.History!.ValidPairs);
        Assert.Equal(20, r.History.RequiredPairs);
        Assert.Equal(70, r.History.WinRatePct);
        Assert.Equal(0.3, r.History.AveragePct20);
        Assert.Equal(0.4, r.History.AveragePct5);
        Assert.Equal(0.2, r.History.MedianPct20);
        Assert.Equal(50, r.History.Close);
        Assert.Equal(45, r.History.Sma20);
        Assert.Equal(1_000_000, r.History.AverageDailyVolume20);
        Assert.Null(BoringOvernightReadyEvaluator.Evaluate(Inputs() with { Snapshot = null }).History);
    }

    /// <summary>
    /// EARNINGS gate (2026-11-17): BLOCKED for a report after the buy-day close, on the buy day with no time, between
    /// the sessions, or before the sell-day open; PASS for a buy-day morning report (with a warning), a sell-day evening
    /// report, or no listing; DATA? when the calendar is unavailable or a date is missing. Synthetic data.
    /// </summary>
    [Theory]
    [InlineData(0, "AFTER_CLOSE", "BLOCKED")]
    [InlineData(0, "NOT_SUPPLIED", "BLOCKED")]
    [InlineData(1, "BEFORE_OPEN", "BLOCKED")]
    [InlineData(1, "NOT_SUPPLIED", "BLOCKED")]
    [InlineData(0, "BEFORE_OPEN", "PASS")]
    [InlineData(1, "AFTER_CLOSE", "PASS")]
    public void EarningsGate(int dayOffset, string timing, string expected)
    {
        var sell = BuyDay.AddDays(1);
        var days = EarningsDays(BuyDay, sell, (BuyDay.AddDays(dayOffset), "TEST", timing), (BuyDay, "OTHER", EarningsTiming.AfterClose));
        var (gate, warning) = EarningsOvernightGate.Evaluate("TEST", BuyDay, sell, days, null);
        Assert.Equal(expected, gate.State);
        if (dayOffset == 0 && timing == EarningsTiming.BeforeOpen) Assert.Contains("already out", warning);
    }

    /// <summary>A confirmation passes only when the calendar cannot answer; a listed report still blocks; it expires.</summary>
    [Fact]
    public void EarningsGate_OperatorConfirmation()
    {
        var sell = BuyDay.AddDays(1);
        var inputs = Inputs();
        var confirmation = CatalystAttestationStore.CreateRecord(new CatalystAttestationInput("TEST", new[] { "COMPANY_IR" }, null), inputs.NowUtc);

        var down = EarningsOvernightGate.Evaluate("TEST", BuyDay, sell, null, "timeout", confirmation);
        Assert.Equal("PASS", down.Gate.State);
        Assert.StartsWith(EarningsOvernightGate.OperatorConfirmedPrefix, down.Gate.Detail);
        Assert.NotNull(down.Warning);

        var listed = EarningsDays(BuyDay, BuyDay, (BuyDay, "TEST", EarningsTiming.AfterClose));
        Assert.Equal("BLOCKED", EarningsOvernightGate.Evaluate("TEST", BuyDay, sell, listed, null, confirmation).Gate.State);

        var unconfirmed = BoringOvernightReadyEvaluator.Evaluate(inputs with { EarningsDays = null, EarningsError = "timeout" });
        Assert.Equal("DATA?", unconfirmed.Gates.Single(g => g.Code == "EARNINGS").State);
        var confirmed = BoringOvernightReadyEvaluator.Evaluate(inputs with { EarningsDays = null, EarningsError = "timeout", EarningsAttestation = confirmation });
        Assert.Equal("PASS", confirmed.Gates.Single(g => g.Code == "EARNINGS").State);
        var other = BoringOvernightReadyEvaluator.Evaluate(inputs with { EarningsDays = null, EarningsAttestation = confirmation with { Symbol = "OTHER" } });
        Assert.Equal("DATA?", other.Gates.Single(g => g.Code == "EARNINGS").State);
    }

    /// <summary>EARNINGS gate: not listed = PASS; calendar error or a missing date = DATA?; a BLOCKED gate makes READY BLOCKED.</summary>
    [Fact]
    public void EarningsGate_NotListedErrorsAndReadyBlocked()
    {
        var sell = BuyDay.AddDays(1);
        Assert.Equal("PASS", EarningsOvernightGate.Evaluate("TEST", BuyDay, sell, EarningsDays(BuyDay, sell), null).Gate.State);
        Assert.Equal("DATA?", EarningsOvernightGate.Evaluate("TEST", BuyDay, sell, null, "HTTP 503").Gate.State);
        Assert.Equal("DATA?", EarningsOvernightGate.Evaluate("TEST", BuyDay, sell, EarningsDays(BuyDay, BuyDay), null).Gate.State);

        var inputs = Inputs();
        var reporting = inputs with { EarningsDays = EarningsDays(inputs.Clock.OvernightBuySessionDate, inputs.Clock.OvernightSellSessionDate,
            (inputs.Clock.OvernightBuySessionDate, "TEST", EarningsTiming.AfterClose)) };
        var r = BoringOvernightReadyEvaluator.Evaluate(reporting);
        Assert.Equal("BLOCKED", r.Status);
        Assert.Contains("Earnings overnight", r.Gates.Single(g => g.Code == "EARNINGS").Detail);
    }

    // ---------- shadow summary ----------

    /// <summary>Outcomes: TOUCHED / NOT_TOUCHED from the complete Day 2 window, PENDING before it ends or before capture,
    /// INCOMPLETE for an incomplete window, NOT_SIGNALLED without READY; the limit of the first READY is used.</summary>
    [Fact]
    public void ShadowOutcomes()
    {
        var entries = new[]
        {
            Entry("AAA", "NOT_READY", null, InWindow.AddMinutes(-10)),
            Entry("AAA", "READY", 10.10m, InWindow.AddMinutes(-5)),
            Entry("AAA", "READY", 10.50m, InWindow),
            Entry("BBB", "READY", 20.20m, InWindow),
            Entry("CCC", "READY", 30.30m, InWindow),
            Entry("DDD", "READY", 40.40m, InWindow),
            Entry("EEE", "NOT_READY", null, InWindow),
        };
        var windows = new Dictionary<(string, DateOnly), BoringOvernightSellWindowAudit>
        {
            [("AAA", SellDay)] = Window(10.20m, true),
            [("BBB", SellDay)] = Window(20.00m, true),
            [("CCC", SellDay)] = Window(31.00m, false),
        };
        var afterDay2 = Et(SellDay, 20, 30);
        var rows = ReadyShadowSummary.Build(entries, windows, afterDay2).ToDictionary(r => r.Symbol);

        Assert.Equal("TOUCHED", rows["AAA"].Outcome);          // first READY limit 10.10 <= high 10.20
        Assert.Equal(10.10m, rows["AAA"].LimitAtFirstReady);
        Assert.Equal(3, rows["AAA"].Evaluations);
        Assert.Equal("NOT_TOUCHED", rows["BBB"].Outcome);
        Assert.Equal("INCOMPLETE", rows["CCC"].Outcome);
        Assert.Equal("PENDING", rows["DDD"].Outcome);          // window not captured
        Assert.Equal("NOT_SIGNALLED", rows["EEE"].Outcome);

        var beforeEnd = ReadyShadowSummary.Build(entries, windows, Et(SellDay, 20, 10)).Single(r => r.Symbol == "AAA");
        Assert.Equal("PENDING", beforeEnd.Outcome);            // 20:00 ET + 16 min not reached
        Assert.Equal(1, ReadyShadowSummary.CountLoggedSessions(entries));
    }

    /// <summary>The summary keeps the window of the first READY, so observe-only late signals can be compared with
    /// final-hour ones; older entries without a window stay null. Synthetic entries. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void ShadowSummaryKeepsWindowOfFirstReady()
    {
        var entries = new[]
        {
            Entry("AAA", "READY", 10.10m, InWindow) with { EntryWindow = "FINAL_HOUR" },
            Entry("AAA", "READY", 10.00m, InWindow.AddMinutes(70)) with { EntryWindow = "LATE" },
            Entry("BBB", "NOT_READY", null, InWindow) with { EntryWindow = "FINAL_HOUR" },
            Entry("BBB", "READY", 20.20m, InWindow.AddMinutes(70)) with { EntryWindow = "LATE" },
            Entry("CCC", "READY", 30.30m, InWindow),
        };
        var rows = ReadyShadowSummary.Build(entries, new Dictionary<(string, DateOnly), BoringOvernightSellWindowAudit>(), Et(SellDay, 20, 30))
            .ToDictionary(r => r.Symbol);

        Assert.Equal("FINAL_HOUR", rows["AAA"].WindowAtFirstReady);
        Assert.Equal("LATE", rows["BBB"].WindowAtFirstReady);
        Assert.Null(rows["CCC"].WindowAtFirstReady);
    }

    // ---------- helpers ----------

    private const string GatePass = BoringOvernightReadyEvaluator.GatePass;

    /// <summary>Inputs in the final hour with a given 1M state on the snapshot.</summary>
    private static void Snapshot1M(DateTimeOffset at, string oneMinuteState, out ReadyInputs inputs)
    {
        var snapshot = Snapshot(at.AddMinutes(-2)) with
        {
            EvaluationRequest = Snapshot(at).EvaluationRequest with { OneMinuteState = oneMinuteState }
        };
        inputs = Inputs(at) with { Snapshot = snapshot };
    }

    /// <summary>
    /// Inputs at 16:30 ET (late window): intraday data stale/missing after the close, Daily data fresh, a sign-off valid
    /// until 17:00 ET, and the given after-hours trade and regular-close reference.
    /// </summary>
    private static ReadyInputs LateInputs(decimal trade, decimal? regularClose)
    {
        var at = Et(BuyDay, 16, 30);
        var snapshot = Snapshot(at.AddMinutes(-2)) with
        {
            EvaluationRequest = Snapshot(at).EvaluationRequest with
            {
                DataFresh = false, DailyDataFresh = true, FiveMinutePermission = null, FiveMinuteStructure = null,
                OneMinuteState = null, ExtensionAtr = null, CurrentVolumeVsAverage = null
            }
        };
        return Inputs(at) with
        {
            Snapshot = snapshot,
            Attestation = Signoff() with { ExpiresAtUtc = Et(BuyDay, 17, 0) },
            LiveTradePrice = trade,
            LiveTradeTimestampUtc = at.AddSeconds(-30),
            RegularCloseReference = regularClose,
            RegularCloseReferenceSource = regularClose is null ? null : "test"
        };
    }

    private static ReadyInputs Inputs(DateTimeOffset? now = null)
    {
        var at = now ?? InWindow;
        var clock = MarketSessionClock.GetSnapshot(at);
        return new ReadyInputs("TEST", at, clock, Snapshot(at.AddMinutes(-2)), false,
            Array.Empty<CatalystHumanReviewRecord>(), Signoff(), Sell("PROVISIONAL", 0.78m), null, "shadow", 0,
            50.00m, at.AddSeconds(-30), "iex", EarningsDays: EarningsDays(clock.OvernightBuySessionDate, clock.OvernightSellSessionDate));
    }

    /// <summary>Empty earnings calendar days from buy to sell date, plus optional rows. Synthetic test data.</summary>
    private static IReadOnlyList<EarningsDay> EarningsDays(DateOnly from, DateOnly to, params (DateOnly Date, string Symbol, string Timing)[] rows)
    {
        var days = new List<EarningsDay>();
        for (var d = from; d <= to; d = d.AddDays(1))
            days.Add(new EarningsDay(d, rows.Where(r => r.Date == d).Select(r => new EarningsRow(r.Symbol, r.Symbol + " Inc", r.Timing, 1e9m, null, null)).ToArray(), "test", InWindow));
        return days;
    }

    private static BoringOvernightCandidateSnapshot Snapshot(DateTimeOffset asOf) => new(
        "snap-1", "TEST", asOf, asOf, "test", "Alpaca", "iex", "test",
        new Dictionary<string, DateTimeOffset>(),
        new BoringOvernightEvaluationRequest("TEST", true, 50, 45, 1_000_000, 70, 0.3, 0.4, 0.2, 0.5, false, "UNKNOWN",
            true, "BULLISH", "HOLD", 1.0, 1.2, 2.0, 2.0),
        null, null, Evidence());

    private static BoringOvernightCatalystEvidence Evidence(params BoringOvernightCatalystArticleEvidence[] articles) =>
        new("Alpaca News", articles.Length == 0 ? "UNKNOWN" : "MATERIAL_EVENT_REVIEW", InWindow.AddHours(-24), InWindow, InWindow,
            true, 1, articles.Length, "MCC-CATALYST-TRIAGE-1.0", articles);

    private static BoringOvernightCatalystArticleEvidence Article(string id, string severity, IReadOnlyList<string>? categories = null) =>
        new(id, "Headline " + id, InWindow.AddHours(-2), "https://example.test/" + id, severity, categories ?? Array.Empty<string>(), "test");

    private static CatalystHumanReviewRecord Review(string articleId, string label, DateTimeOffset? at = null) =>
        new(Guid.NewGuid().ToString("N"), "TEST", articleId, "Headline " + articleId, "https://example.test/" + articleId,
            InWindow.AddHours(-2), "Alpaca News", label, "MCC-CATALYST-TRIAGE-1.0", "synthetic test review note text", at ?? InWindow.AddHours(-1));

    private static CatalystAttestation Signoff() =>
        new("att-1", "TEST", BuyDay, new[] { "SEC_EDGAR" }, null, Et(BuyDay, 15, 0), Et(BuyDay, 16, 0));

    private static ReadySellEvidence Sell(string status, decimal? targetPct, params (string Code, bool Passed)[] failing)
    {
        var gates = new List<SellLimitEvidenceGate>
        {
            new("SIP_REQUIRED", true, "test"), new("HISTORY_40_OF_40", true, "test"),
            new("REFERENCE_CLOSE", true, "test"), new("WALK_FORWARD_VALIDATION", true, "test"),
            new("ATR_PARITY", false, "no TOS data", Required: false)
        };
        foreach (var (code, passed) in failing)
        {
            gates.RemoveAll(g => g.Code == code);
            gates.Add(new(code, passed, "test"));
        }
        return new ReadySellEvidence(status, 50, targetPct, gates);
    }

    private static ReadyShadowEntry Entry(string symbol, string status, decimal? limit, DateTimeOffset at) =>
        new(Guid.NewGuid().ToString("N"), symbol, BuyDay, SellDay, at, status, "shadow", limit, limit is null ? null : 10m, 1m, Array.Empty<string>());

    private static BoringOvernightSellWindowAudit Window(decimal high, bool complete) =>
        new(BuyDay, SellDay, Et(BuyDay, 15, 59), 10m, Et(SellDay, 7, 0), Et(SellDay, 20, 0), 780, 400,
            complete ? 0 : 5, Array.Empty<DateTimeOffset>(), null, null, high, complete);

    private static DateTimeOffset Et(DateOnly date, int hour, int minute)
    {
        var local = date.ToDateTime(new TimeOnly(hour, minute), DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Eastern.GetUtcOffset(local)).ToUniversalTime();
    }
}
