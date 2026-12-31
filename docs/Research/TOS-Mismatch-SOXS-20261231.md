# SOXS 5M permission mismatch, 2026-12-31

MCC alerted EXECUTION READY on the 07:47 AZ bar (41.33, IEX). The Thinkorswim (TOS) 1M chart showed 5M PERMISSION NO; the TOS 5M chart showed YES. Times are AZ standard time.

## Finding: the alert came from IEX data

5M bars built from delayed 1m bars (request end at least 16 minutes old, offline, not stored), with the latch rule from `docs/Charts/1M/MainStudy.txt`.

| Completed 5M bar | SIP close | SIP EMA9 - EMA20 | SIP sets permission | IEX close | IEX EMA9 - EMA20 | IEX sets permission |
|---|---|---|---|---|---|---|
| 07:30 | 40.800 | -0.123 | no | 40.830 | +0.023 | no |
| 07:35 | 41.170 | -0.084 | no | 41.110 | +0.043 | yes |
| 07:40 | 41.340 | -0.036 | no | 41.365 | +0.084 | yes |

- On consolidated (SIP) bars EMA9 stays below EMA20, so permission is NO. This agrees with the TOS 1M chart.
- On IEX bars EMA9 is above EMA20 from the thin pre-market, so permission turns YES. This is what MCC used.
- SIP results are the same with history from 2026-12-30 or from today only.
- The SIP values projected onto the forming 07:45 bar at 41.23 (EMA9 41.076, EMA20 41.088) match the TOS 5M header (41.08, 41.09).

## Why the TOS 5M chart showed YES: carried over from before the open

- The operator pasted the installed 5M study on 2026-12-31. Its code is identical to `docs/Charts/5M/MainStudy.txt`.
- The screenshot shows cyan PREPARE TO BUY arrows on the pre-market 07:15, 07:20, and 07:25 bars. That state needs permission YES, so permission was already YES before the open.
- Pre-market, the study can neither set nor release it: with no session VWAP, the bar's own close stands in, so "above VWAP" and "below VWAP" are both false.
- After the open, no two bars closed below VWAP with EMA9 under EMA20, so nothing released it.
- The 5M study has no new-day reset for permission. The 1M study and MCC both reset each day. The 1M study's comment assumes the 1 D 5M chart starts fresh; this screenshot shows it did not.

Not checked: the exact earlier bar that set it.

## Limits

One symbol, one minute. It does not show that other mismatches have the same cause. No formula was changed.
