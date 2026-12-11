# Sell-off day review: READY alerts, VXX and a market filter (2026-12-10)

Research only. Never READY, never a quote, never a trade instruction. Times are AZ standard time. Prices are Alpaca IEX; changes are before fees and are not fills.

## Market
- SPY: prior close 724.61, open 718.06, high 725.58 at 07:40, close 703.47 (-2.92% on the day, -2.03% from the open).
- QQQ: -3.27% on the day. VXX: +14.28%. UVXY: +21.13%.

## READY alerts
- 26 alerts, median change to the close -3.07%, 6 above the alert price. 12-04 to 12-09 medians: +0.16%, -1.02%, +0.31%, +1.26%.
- 9 alerts fired 07:46-07:54, just after SPY's high and just after MCC started (07:45, late), all of them long.

## VXX
- Flagged by the automatic scan from 08:30. No EXECUTION READY: the 1M close was above the 2.00 ATR extension block (8.05 ATR at 08:31, 24.6 ATR recomputed at 10:51 from IEX 1m bars; the arithmetic checks out).
- HOT · EXTENDED alerts from 10:51 at 22.56; the day's high was 23.46 at 11:40.

## Would an SPY filter have helped?
Test: each logged READY alert (2026-12-04 to 12-10, 203 with a close) split by whether SPY's last finished 5m bar was above or below its session VWAP (`scripts/validation/ready_alerts_vs_spy.py`, arguments: a folder holding `spy.json` from `/api/market-data/bars` and `oc.json` from `/api/market-data/ready-watch/outcomes`).

| Group | Alerts | Median to close | Above alert price |
|---|---|---|---|
| SPY above VWAP | 51 | +0.23% | 29 |
| SPY below VWAP | 152 | +0.18% | 83 |

**No.** The split does not separate good alerts from bad, and on 12-10 the five alerts fired with SPY above VWAP did worst (-5.91%). No signal rule was changed. Five sessions are far too few to choose another filter.

## Day's Winners
None of the top 15 gainers (07:45-13:56) got a READY alert: 3 were assessed and never READY, 12 were never flagged.

Why the 12 were not flagged (checked 2026-12-10):
- **11 never reached $3.** CNEY, OLOX, TOPP, JUNS, PDC, AURE, ICCM, YDKG, YXT, NXL and HDRN peaked between $0.30 and $2.39. Every scan study requires at least $3 (`AutoMomentumScanRules.EvaluateScanners`), and `AutoMomentumScanService` only fetches 5m bars for last prices $3 to $501, so these are listed but never evaluated. This is the rule working as written.
- **ACOR has no usable data.** Alpaca returned no IEX 5m bars for 2026-12-04 to 12-10, and its latest IEX trade is $0.656 dated 2024-04-11. The movers list showed $24.83 and +3656%, which MCC cannot verify; do not treat it as a real gain.

The user's friend traded VXX on 2026-12-10 (see VXX above).
