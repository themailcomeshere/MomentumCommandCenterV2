# Forward test of the Overnight scanner rules (2026-12-14)

Research only. Never READY, a quote, or a trade instruction. **No rule change proposed.**

**Data:** 520 picks on 11 scan nights (2026-11-17 to 2026-12-10), from the archived scans in `MCC-Data\scanner-exports` (one per scan date). Buy close and next open: completed delayed-SIP Daily bars. Sell window: next day 07:00-20:00 ET high from completed delayed-SIP 1m bars. No fills, spread, or fees. Script: `scripts/validation/scanner_forward_test.py`.

## All picks

| Measure | Mean | Median |
|---|---|---|
| Buy close to next open | -0.04% | -0.20% |
| Buy close to sell-window high | +2.25% | +1.50% |

61% of picks traded at least 1% above the buy close at some point in the next sell window. A high is not a fill, and it says nothing about the low in the same window.

## Rules: passing minus failing picks on the same night (percentage points)

| Rule | Next open | Sell-window high | Pass / fail |
|---|---|---|---|
| median at least the average | -0.34 (t -1.2) | -0.65 (t -1.6) | 245 / 181 |
| 5D above 20D average | -0.46 (t -1.6) | -0.38 (t -0.5) | 420 / 6 |
| today's gap under 3% | -1.39 (t -0.8) | -3.71 (t -1.9) | 417 / 9 |
| above the 20-day SMA | +0.49 (t +0.6) | +0.72 (t +0.6) | 421 / 5 |
| all six rules | -0.29 (t -0.9) | -0.93 (t -2.4) | 234 / 192 |
| 5D minus 20D in the night's upper half | +0.15 (t +0.4) | +0.58 (t +1.1) | 206 / 220 |

**Reading:** no rule separated better nights. The one figure past t = 2 (all six rules, sell-window high, **worse**) is one of 12 comparisons, so chance could produce it; "median at least the average" also tends to pick calmer stocks, which reach lower highs.

## Limits

- ON win % at least 60 and the 0.10% average could not be tested: your Thinkorswim scan already applies them, so no pick failed.
- V3 Boringness could not be tested: the archive did not keep the V3 columns. Exports from 2026-12-14 on keep them.
- The 2026-12-14 scan was exported while columns still read "loading" and is left out.
- 11 nights is small; t-values treat nights as independent. Weekday effects were not examined.
