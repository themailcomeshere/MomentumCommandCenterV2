# READY entry with sell-signal exits: rules written before the run (2026-12-30)

Operator 2026-12-30: "we aren't going for X-minute holds: we're following TOS/MCC Buy/Sell signals". Written before any exit was measured. Research only; no formula change.

## Trades
- Entry: the first READY alert per symbol per session, bought at the next 1m bar's open.
- Exit: decided on a completed 1m bar, sold at the next 1m bar's open. No stop or target is added.
- Any trade with no sell signal is sold at 15:55 ET (the study's end-of-day exit).
- A missing fill bar leaves the trade unscored; no substitute price.

## Three exit versions
| Version | Sells on the first |
|---|---|
| A | Thinkorswim 1M `PREPARE TO SELL` or `SELL` (`docs/Charts/1M/MainStudy.txt` rules) |
| B (primary) | Thinkorswim 1M `SELL` (confirmed) only |
| C | MCC held-position `PREPARE TO SELL` or `SELL` (MCC's engine, which also uses 5M structure and extension) |

B is primary because the operator, before any exit was measured, described the use: prepare on `PREPARE TO SELL`, submit the sell on `SELL`. A and B are a rebuild of the study's formulas on SIP bars, not Thinkorswim itself; the rebuild is checked against the study text before the run.

## Data
The 24 sessions from 2026-11-02 to 2026-12-07 (same stock picking and alerts as `Signal-Outcome-Extended-20261229.md`) for the verdict; the nine counted sessions from 2026-12-08 reported separately. These sessions' entries and fixed-time results are already known; their sell-signal exits are not.

## Verdict, fixed now
Per version, on the 24 sessions: typical trade (median of daily medians) +0.20% or better, 60% or more of days positive, mean above 0, and above SPY over the same minutes. All four or "not shown". No spread or fees are deducted, so a pass would still need a cost check. Also reported: minutes held, share of winners, and worst trade.

A pass by A or C alone, when B is primary, is a lead to test again on other sessions, not a result.
