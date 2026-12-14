# VXX intraday +1% target and stop test (2026-12-14)

Research only. Not READY, a quote, or a trade instruction. Requested by the operator ("Yes, test it", 2026-12-14).

## Method

- Data: Alpaca **IEX** 1-minute bars, split-adjusted, 2024-12-02 to 2026-12-11. IEX is partial: touches of a target or stop can be missed.
- Sessions: 508 seen, 454 used. A session is used only if it has a 09:30 ET bar and a bar at or after 15:55 ET. No bar is substituted. Median 297 of 390 minutes present.
- Rule: buy at the 09:30 ET bar's open, sell at +1%, at the stop, or at the last bar's close. When one bar holds both, the stop counts first. A gap through a level fills at that bar's open.
- Cost: shown at 0.00% and at an assumed 0.05% round trip.
- Halves: first 227 sessions (to 2026-01-07), held-out 227 (from 2026-01-08). Long only. One entry time.
- Script: `scripts/validation/vxx_target_stop.py` (writes nothing into MCC stores).

## Result

Price touched +1% above the open at some point on 62.1% (first half) and 63.9% (held out) of days.

Mean return per day, 0.05% cost:

| Stop | First half: target hit / mean | Held out: target hit / mean / t |
|---|---|---|
| 0.5% | 44.1% / +0.114% | 36.6% / -0.000% / 0.00 |
| 1% | 54.2% / +0.103% | 48.9% / -0.011% / -0.17 |
| 2% | 56.8% / -0.078% | 59.0% / -0.038% / -0.43 |
| none | 62.1% / -0.165% | 63.9% / -0.084% / -0.72 |

## Conclusion

No tested stop made money after cost on the held-out half. The tight stops looked good in the first half (t about 2.1 and 1.5) and fell to breakeven on the held-out half.

Not tested: other entry times, entry conditions (for example SPY weakness), other targets, or short selling.
