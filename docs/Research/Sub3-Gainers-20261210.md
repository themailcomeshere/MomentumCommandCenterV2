# Sub-$3 gainers, measured on the side (started 2026-12-10)

Research only: no alert, no signal, no rule change, so the observe-only count is unaffected.

**Data:** MCC already saves Alpaca's top-50 gainers every 30 seconds, so no new logging was added. `scripts/validation/sub3_gainers.py` takes each symbol and session first listed under $3 (warrants, rights and units left out) and measures with IEX 5m bars from the first full bar after that listing to the last bar of the session. Full rows: `Sub3-Gainers-20261201-20261210.json`.

## First run: 2026-12-01 to 12-10 (8 sessions)
- 331 symbol-days under $3; **178 measured, 153 missing** (no usable IEX bars near the listing time or near the close). The missing ones are probably the thinnest names, so this is not the whole group.
- From the first bar after listing to the session's last bar: median 0.00%, mean +3.87%, 86 of 178 above entry.
- 44 closed up 10% or more and 44 closed down 10% or more.
- Median best point +9.08%, median worst point -6.71%.
- By day the median ran from -7.64% (12-07) to +9.74% (12-03).

**Reading:** a coin flip with wide swings. The positive mean comes from a few large winners. Before fees and bid-ask spread, which are large under $3, so a real result would be worse. Not a case for changing the $3 floor.

**To run again** (after more sessions): `python scripts/validation/sub3_gainers.py <scanner-discoveries.jsonl> <from> <to> <out.json>` with MCC running.
