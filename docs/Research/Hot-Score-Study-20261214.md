# Does the Hot score (HOT-0.1) predict what happens next? (2026-12-14)

**Answer: it predicts the size of the next move, not its direction.** No weight, chase penalty or reordering is proposed.

## Method

`python scripts/validation/hot_score_study.py <cache-dir>` (cache from `scan_d_study.py`). Each symbol's first logged score of a session, 11 sessions 2026-11-30 to 2026-12-14. Entry = open of the next minute's IEX 1m bar; horizons use exact minutes; no fills or costs. 2,082 scores measured; 901 had no next-minute IEX bar (HOT 40%, WARM 30%, COOL 27%). Later prices come from IEX bars, not later scan-log lines, so symbols that dropped off the scan are not lost.

## Price after the score (all sessions pooled, median %)

| Band | +15 min | +30 min | +60 min | Close | 60 min: up 5%+ / down 5%+ |
|---|---|---|---|---|---|
| HOT 70+ | +0.15 | +0.19 | +0.24 | −0.09 | 10% / 9% |
| WARM 40–69 | +0.00 | +0.03 | +0.04 | −0.05 | 2% / 2% |
| COOL < 40 | +0.00 | +0.00 | −0.01 | −0.14 | 1% / 1% |

The small pooled HOT advantage does not survive a same-day comparison: HOT beat COOL in 5 of 11 sessions (15 min), 5 of 10 (30 min), 4 of 9 (60 min) and 4 of 11 (close). Pooling mixes days, and the days differ.

## Rank correlation inside each session (mean; sessions positive)

| Input | +30 min | +60 min | Close |
|---|---|---|---|
| Hot score | −0.003; 7/11 | −0.004; 5/11 | −0.000; 5/11 |
| RVOL | −0.009; 6/11 | +0.033; 7/11 | +0.036; 8/11 |
| From open | +0.005; 5/11 | −0.020; 4/11 | −0.009; 6/11 |
| % change | +0.063; 6/11 | +0.052; 7/11 | +0.041; 7/11 |
| Day volume | −0.020; 5/11 | −0.024; 5/11 | +0.015; 4/11 |
| **Score vs size of move** | **+0.27; 11/11** | **+0.24; 11/11** | **+0.18; 11/11** |

## CHASE rows

Too few to judge (HOT 4–5, WARM 9–16, COOL 2–3 per horizon).

## Limits

11 sessions; one score per symbol per session; many thin names have no entry bar; the size relationship is partly expected because two inputs measure how far the price has already moved.
