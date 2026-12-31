# Why Overnight READY ends in DATA? (2026-12-31)

**Cause:** the Nasdaq earnings calendar (`api.nasdaq.com`) is not answering this PC. The EARNINGS gate fails closed, so no symbol can reach READY.

Evidence:
- `GET /api/market/earnings/week` on 2026-12-31: all five days fail with the 15-second client timeout.
- Direct requests from this PC (PowerShell, and curl with browser-like headers) time out after 20 seconds. `www.nasdaq.com` times out too; `www.sec.gov` answers, so the internet connection works.
- `ready-shadow-log.jsonl`: EARNINGS is non-passing on every check for buy sessions 2026-12-29, 12-30 and 12-31. It was not non-passing on 12-15 or 12-16. When it started between 12-16 and 12-29: Data not found in sources.
- Why Nasdaq stopped answering: Data not found in sources.

Final-hour checks where EARNINGS was the only non-passing gate (these show the outage blocked otherwise passing checks; they are not READY signals and are not counted):

| Buy session | Final-hour checks | Only EARNINGS | Symbols |
|---|---|---|---|
| 2026-12-29 | 44 | 22 | OKE, ALHC, CXW |
| 2026-12-30 | 109 | 33 | UPS, EAT |
| 2026-12-31 | 152 | 57 | ALHC, DT |

No code changed. A fix changes how a safety gate gets its data, so it needs an operator decision.

Fix (operator decision 2026-12-31): per-symbol operator confirmation, used only when the calendar cannot answer.
