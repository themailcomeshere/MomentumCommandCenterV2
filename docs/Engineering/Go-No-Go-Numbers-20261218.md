# What the numbers must show before acting: Intraday and Overnight (2026-12-18)

Purpose: one page that says what "go" means in numbers, where each strategy stands, and what the scorecards do not cover. It adds no new pass mark. Every mark below is one the operator already approved (Intraday observe-only 2026-12-14, Intraday plan 2026-12-15, Automated Overnight Stage 0 2026-12-15). Items marked **PROPOSED** are my additions and need an operator decision before they count.

This is evidence, not advice. It is not a trade instruction and it does not enable order submission (NOT IMPLEMENTED, unchanged).

Figures read from the live MCC (`50ee2f9`) on 2026-12-18 about 07:40 AZ. Alerts and trades are IEX 1m, exact bars, no fills.

---

## 1. Intraday EXECUTION READY, observe-only scorecard (approved 2026-12-14)

All six must be met. Today: **none is met**, and criterion 6 is not yet measurable.

| # | Needs | Now | Gap and what it takes |
|---|---|---|---|
| 1 | 20 counted sessions and 150 scored alerts | 6 sessions, 144 alerts | 14 more sessions. Alerts will pass 150 within one or two sessions, so sessions are the limit. Earliest date about 2027-01-08 if every weekday counts (2026-12-25 is closed; whether the 2026-12-24 early close counts: Data not found in sources). |
| 2 | Median of the daily medians at least **+0.20%** | -0.10% | With 20 sessions the median is the average of the 10th and 11th ranked daily medians, so at least about 10 sessions must be at or above +0.20%. Today 3 of 6 are positive and only 2 of 6 clear +0.20% (12-09 +0.53%, 12-17 +0.45%; 12-08 +0.17% does not). |
| 3 | Daily median above zero on at least **60%** of sessions | 3 of 6 (50%) | Needs 12 of 20, so at least 9 of the next 14. |
| 4 | Mean of daily means above zero | -0.17% | Needs the later days to outweigh the two -1.3% days (12-14, 12-16). |
| 5 | Median of daily medians above zero after subtracting SPY | -0.26% | Alerts have to beat the market over the same 60 minutes, not just rise with it. |
| 6 | At least 20 alerts compared on the TOS 1-minute chart, 90% matching | 0 of 0 | Operator work: about two comparisons per session. Without it this row cannot pass, whatever the prices do. |

## 2. Intraday plan shadow INTRADAY-PLAN-1 (approved 2026-12-15)

Fixed plan: entry at the next 1m open, 1.0% stop, 1.0% target, 60-minute exit, assumed 0.37% round-trip cost, SPY-adjusted.

| # | Needs | Now | Gap |
|---|---|---|---|
| 1 | 20 sessions with a resolved trade and 60 resolved trades | 9 sessions, 156 trades | 11 more sessions. Trades are already enough. |
| 2 | Mean after cost and SPY at least **+0.10 points** | -0.42 | Gross minus SPY is about -0.05% now; it must reach about **+0.47%** (0.37% cost plus 0.10). A gap of about 0.5 points per trade. |
| 3 | 95% lower bound of that mean above 0 | -0.505 (as last read) | Follows from 2, with a wide range because trades on one day move together. |
| 4 | At least 55% of sessions positive after adjustment | 0 of 9 | Needs about 11 of 20; at best 11 of the next 11. |
| 5 | At least 70% of first alerts have a complete 1m path | 156 of 233 (67%) | Fails on IEX coverage. The only repair in sight is delayed SIP 1m bars for the simulation, which is an open operator decision (To-Do). |
| 6 | No trade loses more than 5% before cost | worst -1.15% | **Met.** |

Reading: this plan loses before cost and loses more after it. Nine sessions is a first reading. Changing the plan's numbers restarts the evidence, so I will not tune it on this sample.

## 3. Automated Overnight Stage 0 (approved 2026-12-15)

Scored exit: Sell at open, minus SPY close-to-open, gross of costs.

| # | Needs | Now | Gap |
|---|---|---|---|
| 1 | 20 buy sessions and 60 resolved trades | 6 sessions, 12 trades | 14 more sessions and 48 more trades. Pace is about 0.8 to 1.3 resolved trades per logged session, so about 35 to 60 more sessions (mid-February to March 2027), and only if the READY check runs every buy window with a fresh scan. |
| 2 | Mean adjusted return at least **+0.20 points** | -0.050% | About 0.25 points short. |
| 3 | 95% lower bound above 0 | -0.434% | With 60 trades the standard error is still about 0.23 points, so even a true +0.2 edge could miss this. |
| 4 | At least 55% of nights positive | 33.3% of 6 | Needs about 11 of 20. |
| 5 | READY beats the not-READY control, with 30 control trades | READY -0.050% vs control -0.394% (23 control trades) | Direction is right (READY is less bad); not scorable until 30 control trades, which `ControlGroupCapture` is filling. |
| 6 | At least 50% of planned buys fill | 60.0% of 20 | **Met.** |
| 7 | No trade loses more than 10% | worst -5.335% | **Met.** |

Gross means over the 12 resolved trades: Sell at open **-0.397%**, limit then open -0.653%, limit then close -1.147%. The measured median spread cost is 0.37% round trip (`docs/Research/Quote-Spread-Study-20261215.md`), so net of spread alone Sell at open is about **-0.77%**. This corrects my reply of 2026-12-17, which said about -1.2%; that figure was from the 12-15 sample.

---

## 4. What the scorecards do not cover

A full pass on sections 1 to 3 still would not show these:

1. **Real costs for Intraday.** The 0.37% is the Overnight symbols' spread. No intraday quote study exists. Slippage and fees: Data not found in sources.
2. **TOS agreement.** MCC's READY time versus the TOS 1-minute chart is 0 of 20. An alert you cannot see on your own chart is not one you can act on.
3. **Live execution.** MCC never places orders. Every result is a simulation with modelled fills. Fills on thin IEX names, halts and gaps are not in it.
4. **Regime.** Sessions so far are all December 2026. The Overnight history also straddles the 2026-12-06 Nasdaq overnight-session launch, which may change close-to-open behaviour (To-Do, Nasdaq item).
5. **Small sample, many looks.** Each daily read of the scorecard is another look at the same data. A lucky stretch can pass.

## 5. PROPOSED extra conditions (not approved; each needs your decision)

- **A. Hold-out.** Do not change any rule or mark after 2026-12-18 without restarting the count (already the rule for signal changes), and report the last 10 sessions separately from the first 10. A pass must hold in both halves.
- **B. Measured intraday cost.** Run the quote-spread study on the intraday alert symbols and replace 0.37% with that figure before criterion 2 of the plan is read as final. Needs a decision on delayed SIP quotes for this use (the 2026-12-15 permission covers the Overnight shadow symbols only).
- **C. First money at small size, outside MCC.** If every approved criterion passes, any real use starts at a size where a total loss of the position is acceptable, for a fixed number of sessions, with the same exit as the simulated plan, and the results are logged against the simulation. This is a risk-limit suggestion for you to set, not a recommendation to trade.
- **D. Tripwire (stop condition).** Once any real use begins, stop and review if the live mean over the first 20 trades is below the simulated mean by more than its standard error. The exact number is yours to set; Data not found in sources.

## 6. Decision path

1. Keep collecting. Nothing changes if you do nothing.
2. At 10 counted sessions (about 2026-12-23 by my count: 4 more from 2026-12-18; the criteria file says 2026-12-22 at the earliest, written when fewer sessions were counted): read the figures. No pass is possible then.
3. At 20: pass or not for Intraday. If not, observe-only continues.
4. Overnight: about 60 resolved trades (about February to March 2027). A pass only lets you decide whether to look at Stage 1; Stage 1 needs you to change the CLAUDE.md rules on order submission and Schwab, and to choose a venue.

## Where I would stop calling it a no-go (my reading)

Not before sections 1 to 3 are met, because they are your own marks. The numbers that would worry me most if they hold at 20 sessions: Intraday gross mean still negative (cost cannot rescue that), and Overnight READY not above its control.

## [Uncertainties]

- The 12-24 early-close and 12-31 handling for "counted session" is assumed, not checked.
- Intraday plan lower bound (-0.505) is from the 12-17 read; the live endpoint does not print it for the current sample.
- The gross-minus-SPY figure (-0.05%) is derived from the net and adjusted means shown on the endpoint, not a separate field.
- "10th and 11th ranked daily medians" is my reading of how the median of 20 values is computed; the code was not re-read.
- Sections 5A to 5D are suggestions, not decisions.
