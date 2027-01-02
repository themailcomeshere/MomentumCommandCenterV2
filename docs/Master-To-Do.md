# Momentum Command Center — Master To-Do

**Updated:** 2026-12-24 (12-23 and 12-24 counted; 2026-12-23 cleanup: finished and superseded items moved to the archive; nothing was marked done).
**Working branch:** `feature/opportunity-quality-classification` (do not modify `master`)
**Main Dashboard:** `frontend/index.html` at `http://localhost:53360/`
**Current handoff:** [NewChatHandoff-20261214.md](NewChatHandoff-20261214.md) · **Daily use:** [MCC-Operator-Guide.md](MCC-Operator-Guide.md)
**History and full item detail:** [2026-12-23](archive/Master-To-Do-History-20261223.md) · [2026-11-13](archive/Master-To-Do-History-20261113.md) · [2026-11-06](archive/Master-To-Do-History-20261106.md)

This is the authoritative checklist. Each open item appears once, tagged **[Repo]** or **[Operator]** (operator items are never completed from code or CI alone).

---

## Next operator actions

**This is the only current list (2027-01-02); it replaces every earlier one.** Times are AZ standard time.

1. 2027-01-04, before 07:30: wake the PC, confirm MCC is running (`http://localhost:53360/` loads) and press Ctrl+F5 once. Leave the PC on with the lid open; from 07:00 MCC holds it awake until 15:00 (`http://localhost:53360/api/keep-awake` shows `holding: true`). It cannot wake a sleeping PC.
2. **WORKSPACE** = **INTRADAY MOMENTUM**: send Thinkorswim 1M comparisons when an alert appears.
3. **WORKSPACE** = **BORING OVERNIGHT**, step **1** (13:00-14:00): **Import TOS CSV**.
4. Same workspace, step **4 READY check**: **Use shortlist (up to 12)** (instead of Use Top 4), then **Check READY now**.
5. On each card showing **EARNINGS DATA?**: check the company investor-relations page or Schwab; only if there is no report before the next open, tick the source and click **Confirm: no report before the next open**.

2026-12-30 is **not counted** (operator "Keep it uncounted", 2026-12-30): MCC started late, at 08:16. The count stood at 10 of 20 sessions that day (11 after 2026-12-31).

## Every trading day

- MCC running before 07:30; no restart 07:30-14:00.
- Confirm any EXECUTION READY alert in Thinkorswim before acting on it (IEX alerts can be false or late).

## Road to "go"

Full gates: [observe-only](Engineering/Observe-Only-Pass-Criteria-20261214.md), [Overnight](Engineering/Automated-Overnight-Pass-Criteria-Proposed-20261215.md), [go/no-go numbers](Engineering/Go-No-Go-Numbers-20261218.md). Figures as of 2026-12-29 (Overnight: 2026-12-24).

- [ ] **[Operator]** Intraday signal: 11 of 20 counted sessions (12-31 counted by operator), 204 scored alerts, typical result -0.37% as of 2026-12-31 (needs +0.20%). Counted dates: `src/MomentumCommandCenterV2.API/App_Data/observe-only-review.json`.
- [ ] **[Operator]** Thinkorswim 1M match: 12 of 21 as of 2026-12-31 (needs 90%; not met). MRVL 2026-12-29 matched on the 13:37 bar (screenshot). VELO 2026-12-29 08:51 bar recorded as a mismatch (Thinkorswim PREPARE TO SELL). ALOY 2026-12-29 matched on the 08:37 bar. Rule (operator 2026-12-29): a match means Thinkorswim is still READY on MCC's alert bar. RGTI and IONQ 2026-12-29 matched on the 08:35 bar (read from screenshots); UAMY matched on 08:30 under that rule (Thinkorswim first showed READY on 08:29). USAR 2026-12-29 matched (MCC READY and Thinkorswim bubble both on the 08:30 bar; read from the screenshot). ANT 2026-12-29 recorded as a mismatch (MCC READY on the 08:17 bar; Thinkorswim appears to show READY near 08:14, expired by 08:17; bar times read from the screenshot; not replayed). The three earlier misses are explained by IEX: [replay](Research/TOS-1M-Mismatch-IEX-vs-SIP-20261223.md).
- [ ] **[Repo]** Intraday plan shadow: -0.41% after cost and SPY, 15 sessions (needs +0.10%).
- [ ] **[Operator]** Overnight Stage 0: 6 of 20 sessions, 12 of 60 trades.
- [x] **[Repo]** 2026-12-31 gap-and-hold entry test: not shown (typical -0.68% on 908 trades; needs +0.20%). No formula change (`docs/Research/Gap-And-Hold-Test-20261231.md`).
- [x] **[Repo]** 2026-12-31 (operator "Yes, build that"): when the earnings calendar cannot answer, the operator can confirm earnings per symbol on the READY card; a listed report still blocks. Shadow-log entries are flagged `earningsOperatorConfirmed`. 793 tests passed.
- [ ] **[Operator]** Overnight, next session: on each pick's READY card, check the company IR page or Schwab, tick the source and click **Confirm: no report before the next open** (only shown while EARNINGS is DATA?).

## Decisions waiting on you

- [x] **[Operator]** 2026-12-31 TOS comparison, HBM 11:10 alert: **mismatch** (MCC 11:09 bar, 20.305, 5M permission YES on IEX; TOS showed no EXECUTION READY, 1M WAIT, 5M PERMISSION NO, SELL - CONFIRMED WEAKNESS). Count now 12 of 21 (57%). Replay: IEX reproduces it, consolidated bars give 5M permission NO like TOS (`docs/Research/TOS-Mismatch-HBM-20261231.md`).
- [x] **[Operator]** V4.1.10 permission reset added to the installed TOS 5M study 2026-12-31. Operator screenshot (CDE): the pre-market 07:20 and 07:25 bars no longer show PREPARE TO BUY arrows, and the 1M and 5M charts both read 5M PERMISSION NO at 09:58. Bars before 07:20 were off screen.
- [x] **[Operator]** 2026-12-31 TOS comparison, CDE: **match** (MCC 09:32 bar, 11.77; TOS 1M EXECUTION READY from the 09:31 bar, still ready on 09:32, EXECUTION EXPIRED on 09:33). Count now 12 of 20 (60%): the 20-comparison minimum is reached, the 90% mark is not met.
- [x] **[Operator]** 2026-12-31 TOS comparison, HBM second alert: **match** (MCC 09:24 bar, 20.335; TOS 1M EXECUTION READY on that bar). Count now 11 of 19.
- [x] **[Operator]** 2026-12-31 TOS comparison, HBM: **match** (MCC 09:19 bar, 20.325; TOS 1M EXECUTION READY from the 09:18 bar, still ready on 09:19, EXECUTION EXPIRED on 09:20). Count now 10 of 18.
- [x] **[Repo]** 2026-12-31 all 17 TOS comparisons replayed on consolidated data (operator "Yes, replay all"): 15 of 17 agree (IEX: 9 of 17). Operator "Not yet" on subscribing to consolidated data (2026-12-31); MCC stays on IEX. See `docs/Research/TOS-Match-All-Comparisons-SIP-20261231.md`.
- [x] **[Repo]** 2026-12-31 BB and PURR replayed (operator request): both mismatches trace to IEX data; see `docs/Research/TOS-Mismatch-BB-PURR-20261231.md`. Count unchanged at 9 of 17 (it measures MCC as it runs, on IEX).
- [x] **[Operator]** 2026-12-31 TOS comparisons: EH **match** (MCC 08:41 bar, 3.025; TOS 1M EXECUTION READY on that bar). BB 08:42 **mismatch** (MCC 08:41 bar, 14.75; TOS had READY on 08:39, EXECUTION EXPIRED on 08:41, and a new READY on the forming 08:43 bar). The 07:47 BB alert was not compared. Count now 9 of 17.
- [x] **[Operator]** 2026-12-31 TOS comparisons: DRAM **match** (MCC 08:05 bar, 37.885; TOS 1M EXECUTION READY). PURR **mismatch** (MCC 08:05 bar, 8.185; TOS 1M WAIT, 5M permission NO on both charts; not replayed). Count now 8 of 15.
- [x] **[Operator]** 2026-12-31 TOS comparison, SOXS: **mismatch**. MCC alerted 07:48:33 AZ on the 07:47 bar (41.33, IEX). The TOS 1M screenshot shows no EXECUTION READY there, 1M STATE WAIT, and 5M PERMISSION NO, while the TOS 5M chart shows 5M PERMISSION YES. Count now 7 of 13. Cause of MCC's alert: IEX data (EMA9 above EMA20 on IEX, below on consolidated bars); see `docs/Research/TOS-Mismatch-SOXS-20261231.md`. The TOS 5M chart showed YES because permission carried over from before the open (the 5M study has no new-day reset); installed code matches the repo. Operator "Yes, add it" 2026-12-31: reset added to `docs/Charts/5M/MainStudy.txt` (V4.1.10); see the next item.
- [x] **[Repo]** 2026-12-30: READY check refills the Top 4: a pick blocked during the run is replaced by the next rank and checked in the same run (operator request). Typed lists are unchanged. Node harness with stubbed checks passed; not yet seen live in the browser.
- [x] **[Repo]** 2026-12-29 signal-outcome study, nine sessions: 60-minute typical result SIP +0.14% (338 alerts, 6 of 9 days positive) vs IEX -0.15% (172); pass mark +0.20%; both ranges include zero. No formula change supported: [study](Research/Signal-Outcome-SIP-vs-IEX-20261229.md).
- [x] **[Repo]** 2026-12-29 extended test, 24 earlier sessions, rules fixed beforehand: signal not shown (typical +0.10%, 58% of days positive; pass marks +0.20% and 60%); none of three rule candidates supported, so no formula change: [results](Research/Signal-Outcome-Extended-20261229.md).
- [x] **[Repo]** 2026-12-30 READY entry with sell-signal exits, 24 sessions: not shown for any version (typical trade TOS `SELL` -0.33%, `PREPARE TO SELL` -0.18%, MCC sell -0.04%; pass mark +0.20%): [results](Research/Signal-Exit-Test-20261230.md).
- [ ] **[Operator]** Real-time consolidated feed: Alpaca **Algo Trader Plus**, "$99 / month" (read 2026-12-23; professional-subscriber terms not stated). MCC is prepared, still on IEX: [switch steps](Engineering/SIP-Feed-Switch-20261223.md). If bought, decide whether the counted sessions restart.
- [ ] **[Operator]** The 4 proposed extra conditions in the [go/no-go numbers](Engineering/Go-No-Go-Numbers-20261218.md).
- [ ] **[Operator]** Allow delayed SIP 1m bars for the intraday plan simulation (IEX misses a minute on about a third of first alerts).
- [ ] **[Operator]** After about 20 sessions of withheld-by-extension data: keep, move or add an exception to the 2.00 ATR entry block.
- [ ] **[Operator]** Exit rule in use (2026-11-18): exit on MCC's sell state confirmed in Thinkorswim, with a hard stop in Schwab at entry. Confirm it still stands before real money.
- [ ] **[Operator]** Before any paper or automated trading: change the "order submission is NOT IMPLEMENTED" rule in `CLAUDE.md` and choose the venue.
- [ ] **[Repo]** After about 20 resolved Stage 0 plans: report fill and trade-through rates and fallback results, and propose Stage 1 criteria.

## Later (not needed for "go")

- [x] **[Repo]** 2026-12-31 bar log memory: compact index built (operator "Compact index"); `market-bars.jsonl` unchanged, every row still indexed. Full copy, 6,700,870 lines: load 12.9 s, 1,071 MB live, 1,570 MB private in a standalone harness (before: 41.6 s in the 2026-12-30 API log for 6,360,021 lines; 853 bytes per bar, now 170). Old and new code returned identical results on the last 1,500,000 rows (3,896 queries, 0 mismatches). 792 Debug tests passed. Memory still grows with the file (about 2.8 GB of rows in December 2026). Running on the new build since 14:13 AZ on 2026-12-31 (Release build and 792 tests passed at `185ed66`, CI run 53038333774): startup index load 13.2 s for 6,700,912 lines, API private memory 3.16 GB just after start.

- [ ] **[Operator]** Overnight screen checks (BORING OVERNIGHT)
  - regular-session capture shows usable intraday bars
  - future-endpoint audit reads PENDING before it is available
  - 20-pair history and current interval shown separately
  - `calc is not defined` error is gone
  - a symbol with all 20 close/open boundaries
  - network check of the three fetch controls
  - full import-to-review workflow
  - Calculated Limit Sell shows every gate
  - evaluation clock opens and closes on time
  - sell window and deadline match the order ticket
  - Similar past nights line reads clearly
  - Mark catalyst negative on a real card
  - thin stock no longer reads DATA?
  - report a real catalyst BLOCKED
- [ ] **[Operator]** Intraday screen checks (INTRADAY MOMENTUM)
  - Main Chart fills on first load
  - set TOS scan D to match MCC Scan
  - VXX shows as a standing symbol
  - delete the duplicate scan D alert
  - held stock shows 5M state when IEX is quiet
  - save a TOS column set for Overnight results
  - layout changes you want
  - import scanner CSV and export availability
  - quality-pool ranking shows provenance and BLOCKED
  - ranking colours
  - READY card moves to #1 and back
  - Hot and READY sounds
- [ ] **[Operator]** Signal feedback, when you notice something
  - AFL catalyst label
  - spot-check the Earnings list
  - wrong or missing CHASE tags
  - is the 1M coverage gate too strict
  - SOXS/SQQQ late-entry cases of 2026-12-02
  - does the quality tag match TOS
  - EXTENDED / HOT BUT EXTENDED cases
  - was Phase-aware worth watching
  - which HOT stocks felt dull
  - add symbols with a pending readout under Catalysts
- [ ] **[Operator] / [Repo]** Research reviews, once enough data exists
  - is the adverse-excursion gate too strict
  - V3 point maps
  - validate Boring Winner
  - History export after each Overnight import
  - re-run the scanner forward test
  - should late-window READY become actionable
  - opening-hold length
  - first SELL state vs hold to close
  - sell-off day review
  - sub-$3 gainers
  - FOMC, CPI and early-close days
  - use phases in ranking
  - widen the quality prefilter (blocked)
  - candidate snapshots for calibration
- [ ] **[Operator] / [Repo]** Overnight trading-session launch
  - which sessions Schwab GTC_EXT covers
  - make sell window configurable
  - do TOS 5m charts show 21:00-04:00 ET bars
  - ATR parity if they do
  - split the test before and after launch
- [ ] **[Operator]** Thinkorswim study and Daily parity
  - compile ATR V2
  - compare Daily OHLC exports
  - range % and ATR % proxies
  - 1m continuity gaps
  - 2026-12-24: note the OVERNIGHT WINDOW label on the 1M chart
- [ ] **[Operator]** Data sources and sell-limit evidence
  - count 429 errors after a session
  - optional Massive cross-check
  - Alpaca storage and display terms
  - 119 matched 5m bars
  - walk-forward on a qualified dataset
  - RKLX price check
  - symbols with no IEX data
  - Daily audit screenshot
  - licensing, retention and rate limits
- [ ] **[Operator] / [Repo]** Catalyst labelling
  - EWTX correction
  - generic-rationale rejection
  - keep unsupported articles UNCERTAIN
  - label batch 1
  - precision and recall (blocked)
- [ ] **[Operator]** Runtime, backup and recovery
  - Get-Latest-And-Test, record SHA and totals
  - startup index load time
  - warm read and append timing
  - assessment timeout retry
  - browser load timing
  - leave MCC running 02:00-07:30 for the gap watch
  - extend macro-events.json before 2027-12
  - start/stop/sign-out test
  - backup and staged restore
  - recovery drills
  - browser diagnostics
  - full Dashboard acceptance
  - longer collector coverage
  - release evidence bundle

---

## 10. Parked (lowest priority — do not start)

- **Recent SIP:** recent-SIP HTTP 403 is established; live, stream and intraday decisions stay on IEX. Delayed historical SIP is allowed for completed Daily bars and for the GTC_EXT sell-window 1m history (2026-11-14).
- **Schwab read-only API:** blocked on developer approval, app registration, callback and read-only scopes. Never order endpoints.
- **Broker execution reconciliation ledger:** only from real redacted broker order/fill records. Never infer fills from OHLCV.

---

## Guardrails (apply to every item)

- Keep Alpaca on IEX for intraday, live and stream data; IEX_PARTIAL is diagnostic only. The delayed-SIP exceptions are listed in [CLAUDE.md](../CLAUDE.md).
- No imputation of missing bars, sessions, prices, timestamps, ATR observations, reference closes or catalyst facts; no nearest-bar substitution.
- Zero news is UNKNOWN, not CLEAR. MATERIAL_EVENT_REVIEW / UNCLASSIFIED map to RISK. READY may pass the catalyst gate only on a recorded, expiring operator attestation (`CATALYST: OPERATOR-ATTESTED`), never by relabelling UNKNOWN as CLEAR.
- Overnight 1M ATR14 is a 1-minute simple ATR, not daily ATR. Overnight RVOL is NOT USED.
- Boring Winner PASS and research defaults are research-only — never READY, a quote, or a trade instruction.
- MCC is decision-support-only; order submission is NOT IMPLEMENTED. The new shutdown endpoint only stops the local process.
