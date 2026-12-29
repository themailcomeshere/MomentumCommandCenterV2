# Intraday observe-only: pass criteria (approved 2026-12-14)

Approved by the operator 2026-12-14 ("Approve, build scorecard"). The observe-only rule still stands (Operator Guide section A): the period ends only on the operator's decision. Passing these would allow that decision; it would not make it, and it is not a trade instruction.

## What is scored

- **INTRADAY MOMENTUM EXECUTION READY** watcher alerts only. HOT · EXTENDED stays observe-only either way.
- Counted sessions only (the existing session and restart rules).
- The 2026-12-24 early-close session counts (operator "Count it" 2026-12-23); its window is 07:30-11:00 AZ.
- The **first** alert per symbol per session, so repeats of one stock do not dominate.
- Price change from the alert's reference close **60 minutes** later, exact IEX bar only (alerts in the last hour are not scored). Each session gives one median and one mean.

## Pass: all six

| # | Criterion | Pass mark |
|---|---|---|
| 1 | Sample | At least **20** counted sessions and 150 scored alerts |
| 2 | Typical result | Median of the daily medians at least **+0.20%** |
| 3 | Consistency | Daily median above zero on at least **60%** of sessions |
| 4 | Losses included | Mean of the daily means above zero |
| 5 | Better than the market | Median of daily medians still above zero after subtracting SPY over the same 60 minutes |
| 6 | Matches Thinkorswim | At least **20** alerts compared on the TOS 1-minute chart, with 90% matching. A match means Thinkorswim is still READY on MCC's alert bar (operator 2026-12-29) |

## Review points

- At 10 counted sessions (2026-12-22 at the earliest): read the figures. No pass is possible yet.
- At 20: pass or not. If not, observe-only continues.
- Do not change a pass mark after reading results without recording why. A signal-rule change restarts the count.

## Why these numbers (choices, not measurements)

- **20 sessions:** daily medians have ranged from about -1.7% to +0.5%, so 10 days cannot separate a small edge from none.
- **+0.20%:** an allowance for spread and fees. Your actual costs: Data not found in sources. Replace it with your own figure.
- **60 minutes:** one fixed horizon, so the best one cannot be picked afterwards. Change it now if you usually hold for a different time.

## Where the four counted sessions stood when approved

The marks were written after seeing these results, so they are not blind.

12-08, 12-09, 12-11, 12-14 (85 scored alerts): median of daily medians **-0.10%**; daily median positive in **2 of 4**; mean of daily means **-0.02%**. Criteria 2, 3 and 4 would fail today; 5 and 6 are not yet measured.

## Scorecard

- INTRADAY MOMENTUM, panel **2.a**, open **After-alert prices (observe-only review)**: the scorecard is above the alert table (`GET /api/market-data/ready-watch/scorecard`). Counted sessions and Thinkorswim counts are kept by hand in `src/MomentumCommandCenterV2.API/App_Data/observe-only-review.json`; Claude adds a date when a session counts.
- **[Operator]** Thinkorswim comparisons for criterion 6 (about two per session).
