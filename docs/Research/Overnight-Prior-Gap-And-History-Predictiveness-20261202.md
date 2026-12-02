# Prior overnight move and trailing history: do they predict the next night? (2026-12-02)

Research only. Never READY, never a quote, never a trade instruction.

**Data:** `D:\source\repos\MCC-Data\overnight-history\20261202-201533\pairs.csv` (export of 2026-12-02): 23,973 close-to-open pairs, 49 symbols from the operator's TOS scanner exports, 2024-12-03 to 2026-12-01, split-adjusted delayed SIP Daily bars. Only consecutive sessions were used (pairs are not formed across missing sessions). These 49 symbols are scanner selections, not the whole market. Method: bootstrap 95% range of the mean (resampling nights); no multiple-comparison correction; Claude's analysis script was run ad hoc (not stored in the repo).

## 1. Is a previous overnight move of 3% or more "too hot"? (the READY Qualification warning)

Previous night's close-to-open move vs the NEXT night's close-to-open return (23,924 pairs):

| Previous overnight move | Nights | Next-night win | Mean | Median | 5th percentile |
|---|---|---|---|---|---|
| under 3% either way | 22,963 | 53.2% | +0.093% | +0.077% | -1.89% |
| 3% or more either way | 961 | 48.4% | -0.174% (95% range -0.33 to -0.02) | 0.000% | -4.24% |
| up 3% or more | 465 | 46.0% | -0.123% (-0.31 to +0.08) | 0.000% | -3.06% |
| up 3% to 5% | 331 | 43.8% | -0.228% (-0.44 to -0.03) | -0.094% | -3.02% |
| up 5% or more | 133 | 51.9% | +0.170% (-0.26 to +0.66) | +0.141% | -3.14% |
| 2% to 3% | 752 | 49.9% | +0.051% (-0.06 to +0.16) | 0.000% | -2.38% |

Reading: after a 3%+ move the next night is worse on average and the bad tail is heavier. The gap is modest and 3% is not a sharp line (2–3% already looks weaker; 5%+ is noisy at n=133). Keeping 3% is reasonable mainly because it removes the heavy downside tail, not because it adds a large edge. "Up 3% or more" alone is not significantly different from zero.

## 2. Does a stock's own trailing overnight history predict its next night? (the READY card history line)

Trailing 20-night statistics computed from the same pairs, then the next night's return (22,944 observations):

| Group | Nights | Next-night win | Mean (95% range) |
|---|---|---|---|
| all | 22,944 | 53.0% | +0.080% (+0.058 to +0.104) |
| scanner-like: win >= 60%, 20D avg >= 0.10%, 5D avg > 20D avg | 3,122 | 54.5% | +0.087% (+0.043 to +0.139) |
| everything else | 19,822 | 52.8% | +0.079% (+0.055 to +0.105) |
| trailing 20-night median >= 1.0% | 74 | 52.7% | -0.036% (-0.496 to +0.415) |
| trailing 20-night median >= 1.4% | 6 | 50.0% | -0.655% (-2.87 to +1.36) |
| trailing 20-night median < 0 | 7,509 | 52.4% | +0.069% (+0.033 to +0.110) |

Spearman rank correlation with the next night's return: trailing median +0.0018, trailing mean -0.0006, 5-day average +0.0094, 20-night win rate +0.0028. All are essentially zero. The scanner-like group beats the rest by about +0.008 percentage points on the mean (win 54.5% vs 52.8%): too small to act on. Both halves of the period agree (first half +0.113%, second half +0.068%), but averaging the scanner-like nights by calendar day (438 days) gives +0.082% with a 95% range of -0.013 to +0.174, so the days overlap and the edge is not established.

**Consequence:** a card line such as "median +1.41%" describes the last 20 nights. In this data it did not forecast the next night. Do not read it as "expected gain". MCC can show what happened in similar past nights (count, win rate, mean, median and a range, with a small-sample warning), but on this evidence the honest typical answer is "about +0.1%, win about 54%, wide range", not +1.2%.

## Limits
- 49 scanner-selected symbols; survivorship and selection are unknown. Not the whole market.
- Several symbols move on the same day (market-wide nights), so the effective sample is smaller than the row count.
- Close-to-open only; the GTC_EXT high-touch outcome (the strategy's actual exit) was not tested here.
- No other READY gates (SMA, volume, catalyst) were applied.
- History is not a forecast. Re-run after more forward snapshots (see Master-To-Do §2c).
