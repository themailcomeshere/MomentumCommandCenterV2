# Extended READY outcome test: results (2026-12-29)

Scored by the rules written before the run: `Signal-Outcome-Extended-Plan-20261229.md`. Research only. No formula change.

24 new full sessions, 2026-11-02 to 2026-12-07, SIP bars, 692 scored first alerts. 33 sessions ran (24 new, 9 original), all with 0 errors.

## Verdict: signal not shown

| 60 minutes after the first alert | New 24 sessions | Pass mark | Met |
|---|---|---|---|
| Typical result (median of daily medians) | +0.10% | +0.20% | No |
| Days positive | 14 of 24 (58%) | 60% | No |
| Mean | +0.26% | above 0 | Yes |
| Against SPY | +0.12% | above 0 | Yes |

- Resampled 90% range of the typical result: -0.11% to +0.27%; 12.5% of resamples reach +0.20%.
- Older 12 sessions (to 11-17): +0.02%, mean -0.35%. Newer 12: +0.22%, mean +0.87%.
- 51% of alerts were higher after 60 minutes.
- Other horizons, typical: 5 min -0.03%, 15 min 0.00%, 30 min 0.00%, to close -0.02% (mean -0.76%).
- Single days ranged from -3.82% to +2.26% typical.

## Rule candidates: none supported

| Skip group | Skipped: alerts, typical, mean | Typical if skipped (base +0.10%) | Older / newer half | Verdict |
|---|---|---|---|---|
| Up 20%+ from prior close | 147, -0.76%, -0.95% | +0.11% | Older: skipping lowered typical (+0.02 to -0.02). Newer: skipped mean +1.95% | Not supported |
| Price under $5 | 99, -0.09%, -1.32% | +0.13% | Newer: skipped typical +0.02%, mean +0.22% | Not supported |
| First 45 minutes | 372, +0.44%, +0.89% | 0.00% | Skipped group positive in both halves | Not supported; the reverse of the first study |

The first 45 minutes looking better than the rest was not a pre-registered candidate, so it does not count as support. It would need its own test on other sessions.

## Calibration: how much the stock picking matters

The nine original sessions with the rebuilt picking: typical +0.04%, 6 of 9 days positive, mean -0.04%, against SPY -0.03% (260 alerts). With MCC's live picks the first study had +0.14%, 6 of 9, +0.11%, +0.08%. The rebuilt picking is a stand-in, and results move by about this much with the choice of stocks.

## Limits
- MCC's engine on consolidated data, not the Thinkorswim study itself.
- Picking is rebuilt from 5m bars; delisted stocks dropped from Alpaca's asset list, operator-added symbols and Morning leaders are missing.
- No spread, fills or costs. Any real result would be lower after them.
- Standard-time sessions from one season only.
