# Switching MCC to the real-time SIP feed (prepared 2026-12-23, NOT switched)

MCC stays on IEX until the operator buys the entitlement and says so. Operator decision 2026-12-23: "Get MCC ready".

## What is ready
- One setting drives the live feed: `MarketData:Alpaca:Feed` (`src/MomentumCommandCenterV2.API/appsettings.json`), now `iex`. It covers the minute-bar stream, assessments, latest trades and, from 2026-12-23, the momentum scanner and gap watch.
- The scanner uses SIP only when the value is exactly `sip`.
- Assessments read their 3-day 1m and 21-day 5m history from the provider on the configured feed, so no history load is needed first.

## Tested (2026-12-23, delayed SIP, every request ending 20 minutes before the run)
- Scanner 5m bars: 40 of 40 symbols, 12,423 bars, HTTP 200.
- Assessment bars: SPY 1m 3 days 2,960; SPY 5m 21 days 3,959; EROC 1m 3 days 830; all labelled `sip`.
- 787 local tests passed on a scratch copy.

## Not tested (needs the subscription)
- Real-time requests, latest-trade snapshots and the websocket stream on SIP.
- A full-universe scan and its request rate during a session.

## Not changed
- Dashboard and report text that says "IEX", and the `IEX_VOLUME_APPROX` / `IEX_GAPS_n` tags, still appear on SIP.
- READY, HOT · EXTENDED and extension-withheld rows record the 1m bar feed in `feed` (added 2026-12-24, after a restart on that code). Older rows have none and are not back-filled. The scorecard does not yet split by feed.

## Switch steps (outside 07:30-14:00 AZ)
1. **[Operator]** Buy Alpaca Algo Trader Plus, then tell Claude.
2. **[Repo]** Claude sets `Feed` to `sip` and records the entitlement in `CLAUDE.md`.
3. **[Operator]** Restart MCC, Ctrl+F5, **WORKSPACE** = **INTRADAY MOMENTUM**, open **Data provider diagnostics** near the bottom: the **Alpaca** card must read **Configured feed: SIP**.
4. **[Repo]** Claude checks the first scan and stream for HTTP errors.
5. **[Operator]** Decide whether the observe-only count and TOS comparisons restart (recommended: yes).

To go back: set `Feed` to `iex` and restart.
