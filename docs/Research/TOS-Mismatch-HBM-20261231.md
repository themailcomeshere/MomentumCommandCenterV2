# TOS mismatch: HBM, 2026-12-31 11:09 AZ

Offline diagnostic replay (CLAUDE.md parity-diagnosis exception; delayed SIP 1m bars, request end at least 16 minutes old; live bar store unchanged).

| | 5M permission | Result on the 11:09 bar |
|---|---|---|
| MCC live (IEX) | YES | EXECUTION READY, 20.305 |
| Replay on IEX | YES (held since 07:30 AZ) | READY (11:09 to 11:11) |
| Replay on SIP | NO, not granted: price not above 5M EMA9 | No READY (11:07 to 11:11) |
| TOS (operator screenshot) | NO | No READY, 1M WAIT |

Reading: the IEX bars caused this alert. On consolidated bars MCC agrees with TOS.

Method note: `market-bars.jsonl` is about 3.3 GB and the replay ran out of memory loading all of it beside the running apps. The IEX pass used a filtered copy holding only HBM rows (`MCC_MARKET_BAR_STORE_PATH`).
