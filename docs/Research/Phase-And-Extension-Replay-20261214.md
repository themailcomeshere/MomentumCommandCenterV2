# Time-of-day, Morning leader and extension-block replays (2026-12-14)

**No change proposed: keep Phase-aware off by default, and keep the 2.00 ATR (1m) block.**

IEX 1m bars, entry at the next minute's open, exact minutes only, no fills or costs. Scripts: `scripts/validation/phase_replay.py`, `scripts/validation/extension_replay.py` (cache from `scan_d_study.py`).

## Morning leaders (2026-12-01 to 2026-12-14): first reading of each state per symbol per day, median %

| State | +15 | +30 | +60 | Close |
|---|---|---|---|---|
| BACK IN RANGE | −0.24 (n=79) | −0.29 (n=80) | −0.41 (n=65) | −0.90 (n=103) |
| EXTENDED | −0.06 (n=97) | +0.00 (n=95) | −0.07 (n=87) | −0.34 (n=116) |
| BELOW VWAP | +0.00 (n=86) | −0.17 (n=86) | −0.41 (n=73) | −0.46 (n=113) |

Same day, BACK IN RANGE beat EXTENDED in 3 of 9 sessions (15 min), 4 of 10 (30), 3 of 8 (60), 6 of 10 (close). Feeding the Red Zone from BACK IN RANGE leaders is not supported.

## Which scans' first flags later reached EXECUTION READY (share of graded symbol-days)

D only 27% (51 of 188); D with others 35%; Pivot with others 23%; 2A with others 19%; 2B only 11%; 1 with others 10%; 1 only 4%. These are the old Scan D rules, before MCC Scan.

D-only flags first seen after 11:00 ET: 45; graded 29; withheld by the block 25; reached READY 0.

## Extension block (2026-12-02 to 2026-12-14): READY withheld, first line per symbol per day

1,072 symbol-days withheld, 782 measurable.

| 1m ATR from VWAP | +30 | +60 | Close |
|---|---|---|---|
| 2–4 | −0.25 (n=237) | −0.21 (n=218) | −0.27 (n=294) |
| 4–8 | −0.11 (n=145) | −0.17 (n=125) | −0.17 (n=219) |
| 8–15 | −0.05 (n=131) | −0.03 (n=116) | −0.15 (n=195) |
| 15+ | −0.09 (n=45) | −0.01 (n=35) | −0.11 (n=72) |

Every band had a negative median, so loosening the block is not supported, including for 2–4 ATR. Other units: 5m ATR under 2.0 did not do better (+60 −0.26 vs −0.08); Daily ATR under 0.15 did slightly better than at or over (+60 −0.11 vs −0.18, close −0.13 vs −0.20) but stayed negative. No unit change proposed.

**Red Zone removal line (4.00 ATR):** 805 symbol-days read 4+ ATR at some point; 19 reached EXECUTION READY later the same day (2%).

## Limits

9–10 sessions; only symbols MCC assessed; IEX gaps leave many signals unmeasured; several groups compared on the same data.
