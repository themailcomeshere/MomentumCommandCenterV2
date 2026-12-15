# Quoted-spread cost study for the Stage 0 shadow log (2026-12-15)

Research only. Operator "Yes, allow it" 2026-12-15: delayed SIP historical quotes (request end at least 16 minutes old). Nothing here is a live quote, READY, or a trade instruction. Per-symbol-day rows are in `D:\source\repos\MCC-Data\research\quote-spread-20261215.csv` (not committed; Alpaca data). Script: `scripts/validation/quote_spread_study.py`. Aggregates: `Quote-Spread-Study-summary-20261215.json`.

## Method
For every symbol-day in the Stage 0 shadow log (83 rows, buy days 2026-12-07 to 2026-12-15):
- **Close spread:** median of (ask − bid) ÷ mid over the last 50 valid quotes before 16:00 ET on the buy day.
- **Open spread:** median over the first 400 valid quotes in 09:30:00–09:31:00 ET on the sell day.
- **Round-trip cost** = close spread ÷ 2 + open spread ÷ 2 (buy at the ask, sell at the bid). No fees, no market impact, no queue position.
- A valid quote has bid > 0 and ask > bid. Missing stays missing; no imputation.

## Results
| Group | Symbol-days | Measured | Median | Mean | 90th percentile | Max |
|---|---|---|---|---|---|---|
| All | 83 | 75 | 0.37% | 0.53% | 1.15% | 2.05% |
| Signalled READY | 23 | 20 | 0.32% | 0.53% | 0.97% | 1.81% |
| Not signalled | 60 | 55 | 0.37% | 0.53% | 1.15% | 2.05% |

Eight symbol-days are unmeasured: the four 2026-12-15 rows (AAON, ATRO, DPC, ZTO) have no sell day yet, and four others returned no valid quotes in a window.

**Cost-adjusted Stage 0 (11 resolved trades, sell at open):** gross mean −0.666%, net mean −1.197%, net median −1.01%.

## What this means
- The approved scorecard row 2 ("beats the market by +0.20 points") is gross. A measured round-trip spread of about 0.3% to 0.5% per overnight trade has to be earned back first, so the practical bar is about +0.5% to +0.7% over SPY before costs.
- The two blind Daily replays (last 90 days +0.37% mean gross, prior 90 days −0.05%) would be near 0% and below −0.4% after a 0.37% median cost. Those replays use Daily bars, so this is a rough comparison, not a result.

## Limits
- One month of December data; spreads vary with volatility and the symbols MCC happened to evaluate.
- Quotes are NBBO at the quote timestamp, not what a retail order at the close or open would receive. Opening auctions can fill inside or outside the quoted spread.
- Fees, borrow, market impact and slippage are Data not found in sources.
