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

## Not explained: why the TOS 5M chart showed YES

With the rules in `docs/Charts/5M/MainStudy.txt`, no completed bar today set permission, and pre-market bars cannot set it. The 5M study also evaluates the forming bar; the 07:45 bar traded up to 41.61, high enough to turn it YES for a moment, but at 41.23 it should read NO. Possible causes, none checked: the study installed in TOS differs from the repository file, or TOS kept a value this rebuild does not reproduce.

## Limits

One symbol, one minute. It does not show that other mismatches have the same cause. No formula was changed.
