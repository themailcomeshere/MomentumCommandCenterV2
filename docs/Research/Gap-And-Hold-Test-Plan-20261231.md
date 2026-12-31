# Gap-and-hold entry: rules written before the run (2026-12-31)

Operator "Yes, test it" 2026-12-31. Committed before any result was measured. Research only; nothing in MCC or Thinkorswim changes.

## Which stocks (known at the open)
US common stocks (ETFs and funds left out by name) with prior close at least $2, prior-day dollar volume at least $10M, and an open at least 5% above the prior close.

## Trade
- Opening range: the high of the 1-minute bars 09:30-09:44 ET.
- Entry: the first completed 1-minute bar from 09:45 that closes above that high, no later than 15:30 ET. Buy at the next bar's open. One trade per stock per day.
- Exit (primary): the first Thinkorswim 1M `SELL` (same rebuild as `Signal-Exit-Test-Plan-20261230.md`, version B), sold at the next bar's open; with no signal, at 15:55 ET.
- Also reported, not part of the verdict: held to 15:55 ET with no signal exit.
- A missing fill bar leaves the trade unscored.

## Data
Every full regular session from 2026-11-02 to 2026-12-30 (early closes 11-27 and 12-24 and holidays left out). 2026-12-31 is left out because the idea came from it. Delayed SIP bars, offline.

## Verdict, fixed now
Pass needs all of: at least 150 trades over 20 days; typical result (median of daily medians) +0.20% or better; 60% or more of days positive; mean of daily means above 0; typical result minus SPY over the same minutes above 0. Otherwise "not shown". One 5% gap level and one 15-minute range only; no other setting will be tried as a result of this run. No spread or fees are deducted, so a pass would still need a cost check.
