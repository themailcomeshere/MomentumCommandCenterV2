# Automated Overnight — Stage 0 shadow simulation

**Date:** 2026-12-14 (operator: "Begin development on the Stage 0 Shadow Log")
**Branch:** `feature/opportunity-quality-classification`
**Rule version:** `AUTO-OVERNIGHT-SHADOW-1`
**Code:** `src/MomentumCommandCenterV2.API/BoringOvernight/AutomatedOvernightShadow.cs` · tests `tests/MomentumCommandCenterV2.Tests/AutomatedOvernightShadowTests.cs`

Research only. Stage 0 never places, stages or prepares an order. Order submission stays NOT IMPLEMENTED (`CLAUDE.md`).

## Purpose

Automated Overnight is planned in stages. Stage 0 records, for every READY session already in the READY shadow log, the orders an automated system **would** have placed, and resolves what they **would** have done from persisted delayed-SIP Day 2 bars. It answers three questions before any money or broker code is involved:

1. How often would a Limit-on-Close (LOC) buy fill without overpaying?
2. How often does the sell limit actually trade through (not just touch)?
3. Which fallback exit is better when the limit does not fill: the Day 2 **open** or the Day 2 **close**? (Open operator question 2026-12-14; both are recorded so the data decides.)

## Stages (for context)

| Stage | What runs | Status |
|---|---|---|
| 0. Shadow simulation | Plan + simulated outcome on every READY session; no orders | Built 2026-12-14 |
| 1. Paper trading | Automated orders to a paper account | Not started; needs an operator decision to change the "order submission NOT IMPLEMENTED" and "Schwab parked" rules in `CLAUDE.md` |
| 2. Human-in-the-loop live | System proposes, operator approves; tiny size | Not started |
| 3. Capped auto live | Hard limits and kill switch | Not started |

## Changes in `AUTO-OVERNIGHT-SHADOW-2` (2026-12-15, operator "Yes, add it")

- **Sell target = the symbol's 20-night median overnight return** (Median ON %) known at the first READY, not the READY card's target and not a fixed +0.5%. New shadow entries store it; the 20 older rows read it from the latest stored candidate snapshot taken at or before the first READY. A missing median or one at or below zero gives `NO_ORDER_NO_MEDIAN_TARGET` (nothing is estimated).
- **Benchmark column "Sell at open (no limit)":** hold from the simulated fill and sell at the Day 2 09:30 bar open, no limit order.
- **A limit sell fills at the 09:30 open when the open is at or above the limit** (price improvement) instead of at the limit price.
- Why: the 90-day replay showed a limit sell lost to selling at the open ([Auto-Overnight-90d-Shadow-20261215.md](../Research/Auto-Overnight-90d-Shadow-20261215.md)). Version-1 numbers above are kept for history; do not mix them with version 2.

## Rules (`AUTO-OVERNIGHT-SHADOW-1`; version 2 changes are listed above)

All parameters are provisional starting values, not fitted or validated. Defaults: `BuyEdgeShare` 0.25, `BuyCapPct` 0.15%, `Tick` 0.01, `AuctionCutoffMinutesBeforeClose` 10.

### 1. Plan (uses only what was known at the session's first READY)

- **No order** when: the first READY is in the observe-only LATE window (`NO_ORDER_LATE_WINDOW`); it is at or after the closing-auction cutoff, regular close − 10 min = 15:50 ET (12:50 ET on an early close) (`NO_ORDER_AFTER_AUCTION_CUTOFF`); or it has no positive price or target % (`NO_ORDER_DATA`).
- **Buy:** Limit-on-Close.
  - `allowance % = max(1 tick as % of price, min(0.25 × target %, 0.15%))`
  - `buy limit = round down to tick( price at first READY × (1 + allowance %) )`
  - The target % is the READY sell-limit target (tested P-quantile or the +0.5% UNTESTED heuristic) logged with the first READY.

### 2. Buy fill

- The closing-auction price is approximated by the buy-day **15:59 ET (12:59 ET early close) SIP 1m bar close**, the same reference close the sell-window history already stores. It is not the official auction print.
- Close proxy ≤ buy limit → filled at the close proxy. Otherwise `BUY_NOT_FILLED` (zero position).

### 3. Sell

- `sell limit = round up to tick( fill × (1 + target %) )`, worked from 07:00 ET on Day 2.
- A minute counts as filled only when its **high ≥ sell limit + 1 tick** (trade-through). A bare touch is not a fill; touches without a trade-through are flagged.

### 4. Fallback exits (both simulated)

| Variant | Limit works | Exit if not filled |
|---|---|---|
| OPEN | 07:00–09:29 ET | Open of the 09:30 ET bar |
| CLOSE | 07:00 ET until the auction cutoff (15:50 / 12:50 ET) | Close of the final regular-session bar (15:59 / 12:59 ET) |

- A missing fallback bar gives `DATA?` for that variant. No nearest-bar substitution.
- **Worst price** = lowest price held before the exit, relative to the fill. The low of the trade-through minute is excluded (order inside the minute is unknown). For the CLOSE fallback the final bar's low is included.
- Returns are **gross**: no fees, spread or slippage (Data not found in sources).

## Data sources

- Plan inputs: the existing READY shadow log (`ready-shadow-log.jsonl`): first READY time, price, target %, window.
- Outcome inputs: persisted delayed-SIP 1m bars for the Day 2 07:00–20:00 ET window, already captured by the existing Day 2 outcome check (operator decisions 2026-11-14 and 2026-12-04). Stage 0 reads the bar store only and adds no new provider request.
- Only rows whose existing Day 2 outcome is `TOUCHED` or `NOT_TOUCHED` (complete SIP window) are resolved; others stay `PENDING` or `INCOMPLETE`.

## Where it shows

- API: `GET /api/boring-overnight/ready/shadow-log`. Each row has `automation` (plan, status, simulated fill, sell limit, `exitAtOpen`, `exitAtClose`), and the report has `automation` (counts and per-variant mean, median, wins, limit exits, worst return and worst price).
- Dashboard: **WORKSPACE** = **BORING OVERNIGHT**, step **4 READY check**, **Shadow log and Day 2 outcomes**. The two Stage 0 summary lines sit above the table, and three columns are added: **Auto plan (LOC buy)**, **Auto exit at open**, **Auto exit at close**. Hover a cell for its detail.
- Older log entries are included: the plan is recomputed deterministically from what each entry logged, so the whole shadow history is simulated, not only new sessions.

## First replay on real data (2026-12-14, `e307467`)

Run on copies of the READY shadow log and the persisted delayed-SIP bars. Local Release tests on the same SHA: 731/731.

- 20 signalled rows: 17 planned, 3 no order (1 late window, 2 after the auction cutoff), 5 buy not filled, 12 resolved, 0 pending or incomplete.
- 4 of the 5 unfilled rows had touched the READY sell limit, so in this sample the Limit-on-Close cap missed names that went on to reach the target.

| Fallback (12 resolved) | Mean | Median | Up nights | Limit fills | Worst exit | Worst price |
|---|---|---|---|---|---|---|
| Day 2 open | -0.756% | -0.392% | 3 | 2 | -5.335% | -6.393% |
| Day 2 close | -1.136% | -0.056% | 6 | 4 | -4.610% | -6.393% |

Gross returns. The 12 rows come from only a few buy dates, so they are not independent. Too few to choose a fallback or to judge the strategy.

## Control group (`CONTROL-GROUP-1`, operator "Yes, build it", 2026-12-15)

Question it answers: do READY sessions do better than the other symbols MCC evaluated in the same buy windows? Stage 0 alone cannot say, because it only simulates READY rows.

- Same plan and exits as above, applied to EVERY shadow-log row (READY, LATE_READY, NOT_READY, BLOCKED, DATA?, OTHER) at one fixed decision time: 15:30 ET (12:30 ET on an early close).
- Reference price = the buy-day 15:30 ET SIP 1m bar close. No bar at that minute = `NO_ORDER_DATA`; a nearby bar is never used.
- Target = the 20-night Median ON % from the latest stored candidate snapshot at or before 15:30 ET (`SNAPSHOT_AT_DECISION_TIME`). Missing or not positive = `NO_ORDER_NO_MEDIAN_TARGET`.
- The row's own READY time, price, target and window are ignored on purpose.
- Reads the bar store only. A symbol that never signalled READY resolves only if its Day 2 SIP window is already in the store. `BoringOvernight:ControlGroupCapture=true` would let the summary also request delayed SIP history for those symbols; it is off by default and needs an operator decision (new use of delayed SIP).
- API: each row has `control`; the report has `controlGroups` (per label: sessions plus the Stage 0 summary). Dashboard: one summary line and a **Control 15:30 ET (sell at open)** column in the same table.
- Limits: the control group covers only symbols MCC evaluated in a buy window (not the whole market), and a row counts once per symbol-session.

### First control-group replay on real data (2026-12-15, build `4cc0bbf`)

Copies of the real shadow log, snapshots and delayed-SIP bars (79 shadow rows); Release tests 741/741 in a clean worktree. Plan statuses: 46 PLANNED, 21 NO_ORDER_DATA, 12 NO_ORDER_NO_MEDIAN_TARGET. Sell at the Day 2 open, gross:

| Group | Sessions | Planned | Resolved | Mean | Up |
|---|---|---|---|---|---|
| READY | 19 | 17 | 12 | -0.650% | 3 |
| LATE_READY | 1 | 0 | 0 | none | none |
| NOT_READY | 8 | 4 | 2 | -0.480% | 1 |
| BLOCKED | 24 | 12 | 4 | +0.844% | 3 |
| DATA? | 27 | 13 | 3 | -0.707% | 1 |

Far too few resolved control rows (9 outside READY) to conclude anything. Most non-READY rows are PENDING because their Day 2 SIP window was never captured (MCC captures history for symbols that signalled). That gap, not the rule, is the limit on this comparison.

## Known limits

- 15:59 close and 09:30 open bars are proxies for the official auction prints.
- A 1m trade-through does not prove queue position or size; the result is not a fill.
- Whether the broker accepts LOC orders by API, and the exact auction cutoff for each listing exchange: Data not found in sources.
- 20 resolved READY sessions existed at the time of writing; any conclusion from a sample that small is weak. No promotion criteria are set yet (see the Master To-Do).
