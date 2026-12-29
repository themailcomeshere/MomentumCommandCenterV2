# Extended READY outcome test: rules written before the run (2026-12-29)

Operator "Measure more" 2026-12-29. Follows `Signal-Outcome-SIP-vs-IEX-20261229.md`. Written and committed before any of the new sessions was measured. Research only.

## Data
- New sessions: every full regular session from 2026-11-02 to 2026-12-07 (standard time only; early close 2026-11-27 and holiday 2026-11-26 left out).
- SIP bars only, delayed historical queries.
- Stocks are picked with only what was known at each moment: every 5 minutes, the top 100 by volume so far, top 100 by trade count so far and top 50 gainers from all US stocks, plus VXX; then MCC's own scan and ranking code; the first 60 flagged are watched. This rebuilds the live scanner from consolidated 5m bars. It is not the live scanner's output, and it leaves out operator-added symbols and Morning leaders. Stocks delisted and dropped from Alpaca's asset list are missing.
- Same engine, repeat rule and scoring as the first study.
- The nine original sessions are rerun with the rebuilt picking, only to show how much the picking method changes the result. They are not part of the verdicts.

## Verdicts, fixed now
**Signal:** on the new sessions, first alerts, 60 minutes later: typical +0.20% or better, 60% or more of days positive, mean above 0, above SPY. All four or "not shown".

**Three rule candidates from the first study** (each would skip a group of first alerts):
1. Stock already up 20% or more from the prior close.
2. Price under $5.
3. Alert in the first 45 minutes after the open.

A candidate is "supported" only if, on the new sessions, the skipped group has at least 50 scored alerts, its typical result and mean are both below 0, skipping it raises the typical result, and this holds in both the older and the newer half of the sessions. Otherwise it is "not supported". No other split found in the new data counts as support; it would need another test. A supported candidate still needs the operator's approval before any formula changes.
