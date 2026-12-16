# Intraday Stage 0 shadow: INTRADAY-PLAN-1 (operator "Yes, build it", 2026-12-15)

Research only. No order is sent, no sound is played, and nothing here is a trade instruction. Endpoint: `GET /api/market-data/ready-watch/intraday-plan`. Dashboard: INTRADAY MOMENTUM, panel **2.a**, **After-alert prices (observe-only review)**, block **Intraday plan shadow**.

## Why
The after-alert report shows what the price did after a READY alert, but a trade needs an exit and a cost. Alerts looked good at 60 minutes and faded by the close, so the exit rule decides the result. This runs ONE fixed plan on every first READY alert so the answer comes from data, not from a story.

## The plan (fixed before any result was scored)
1. **Which alerts:** the first READY alert per symbol per session, from 2026-12-07. Later re-alerts on the same symbol are ignored (one position per symbol per day).
2. **Entry:** the open of the first 1m bar at or after the alert (IEX 1m bars). No bar at that minute: NO_ENTRY.
3. **Stop** 1.0% below entry, **target** 1.0% above, **time exit** at the close of the 60th bar, or the last bar before the session close.
4. **Conservative ordering:** a bar that touches both counts as the stop. A bar that opens through the stop fills at its open (worse). A bar that opens over the target fills at the target (not the better open).
5. **No imputation:** a missing 1m bar before the plan has exited is PATH_GAP and the trade is excluded and counted. No neighbouring bar is used.
6. **Cost:** an assumed 0.37% round trip, the median quoted spread on the Overnight shadow-log symbols (`docs/Research/Quote-Spread-Study-20261215.md`). It is NOT measured on intraday alert symbols. Replace it when an intraday quote study exists.
7. **Market adjustment:** the net return minus SPY's move from the entry bar's open to the exit bar's close.
8. The 1.0% / 1.0% / 60 minutes numbers are placeholders. They were scale-checked against the spread of the 60-minute high and low after READY alerts (median high +0.61%, median low -1.14%), not tuned on outcomes. Changing them restarts the evidence and needs an operator decision.

## Pass criteria: APPROVED by the operator on 2026-12-15 ("Approve as written"), unchanged from the proposal
Change a mark only by operator decision, and edit the constants in `IntradayPlanScorecard` and this table together (`IntradayPlanScorecard.CriteriaApproved` is true).

| # | Name | Pass mark | Why |
|---|---|---|---|
| 1 | Enough history | At least 20 sessions with a resolved trade and 60 resolved trades | Trades on one day share market moves. |
| 2 | Beats SPY after costs | Mean (net of cost, minus SPY) at least +0.10 percentage points | Leaves headroom for slippage the 0.37% does not cover. A guess. |
| 3 | Not luck | 95% lower bound of that mean (whole days resampled, fixed seed) above 0 | Same method as the Overnight scorecard. |
| 4 | Consistent | At least 55% of sessions have a positive adjusted mean | Stops a few big days carrying the average. |
| 5 | Measurable | At least 70% of first alerts give a complete 1m path | IEX 1m bars are missing for thin names; below this the result describes only liquid names. |
| 6 | No disaster | No resolved trade loses more than 5% before costs | A gap check; the stop is 1%. |

All six must be measured and met. Passing lets the operator decide the next stage; it starts nothing.

## First replay (2026-12-15, independent Python replay, `scripts/validation/intraday_plan_replay.py`)
164 first alerts over 7 sessions (2026-12-07 to 2026-12-15): 110 simulated, 4 no entry bar, 50 with a missing minute before an exit (coverage 67%, below criterion 5's 70%).
- Before cost: mean -0.13%. After the assumed 0.37%: -0.50%. After cost and SPY: -0.40%.
- Exits: 37 target, 50 stop (8 of them gaps), 23 time or close. 38 of 110 trades positive after cost.
- 0 of 7 sessions had a positive adjusted mean; the 95% lower bound is -0.52 points.
- Worst trade -1.15% before cost.
So far the plan loses before cost and loses more after it. Seven sessions is far short of criterion 1, so this is a first reading, not a verdict.

## Limits
- IEX 1m bars only; thin names have missing minutes. Consolidated (SIP) minute bars would raise coverage but are a new use of SIP data that needs an operator decision.
- Fills are modelled at bar prices: no queue, no slippage beyond the assumed cost, no halts.
- One plan only. Variants (other stops, targets, hold times) are deliberately not scored here, so the pass marks are not hunted after the fact.
