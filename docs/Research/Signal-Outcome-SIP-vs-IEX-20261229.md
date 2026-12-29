# READY signal outcomes on consolidated (SIP) and IEX bars (2026-12-29)

Research only. Operator "Yes, measure it" 2026-12-29. Not READY, a quote or a trade instruction. No rule was changed.

## Question
How did READY perform when computed on consolidated data (a stand-in for the Thinkorswim chart), and is there a formula change the results support?

## Method
- Sessions: the nine counted ones (2026-12-08, 09, 11, 14, 16, 17, 22, 23, 24). 2026-12-24 closed early.
- Symbols: at each minute, the symbols MCC's scanner had flagged (first 60), from `auto-momentum-scans.jsonl`.
- MCC's replay engine (opening hold 15 min) ran once per minute on each, once with SIP bars and once with IEX bars. Alerts follow the watcher's repeat rule.
- Scored like the scorecard: first alert per symbol per session, change from the alert bar's close to 60 minutes later; "typical" is the median of daily medians. Alerts without that price are left out.
- Harness: `scripts/validation/signal_outcome_study/`. SIP: 7,671 to 22,700 evaluations per session, 0 errors on both feeds.

## Check against MCC's live record
| Same nine sessions | Alerts scored | Typical | Positive days | Mean | vs SPY |
|---|---|---|---|---|---|
| MCC live scorecard (IEX) | 183 | −0.17% | 4 of 9 | +0.03% | −0.13% |
| Replay on IEX bars | 172 | −0.15% | 4 of 9 | +0.09% | −0.18% |

The replay reproduces the live result closely.

## Result
| 60 minutes after the alert | SIP | IEX | Pass mark |
|---|---|---|---|
| Alerts scored | 338 | 172 | |
| Typical | **+0.14%** | −0.15% | +0.20% or better |
| Positive days | 6 of 9 | 4 of 9 | 60% or more |
| Mean of daily means | +0.11% | +0.09% | above 0 |
| vs SPY | +0.08% | −0.18% | above 0 |
| Alerts that rose | 50% | 44% | |
| Entry one minute later: typical | +0.14% | −0.26% | |
| Typical, 90% resampling range | −0.38% to +0.39% | −0.82% to +0.49% | |

- SIP meets three of the four result conditions and misses the typical-result mark.
- The range includes zero and +0.20% for both feeds: nine sessions cannot tell them apart from either.
- Daily typical on SIP ran from −1.13% (2026-12-14) to +0.50% (2026-12-17).
- Symbol-sessions alerting on both feeds: 173 (SIP +0.20%, IEX 0.00%). SIP only: 185 (0.00%). IEX only: 29 (−0.19%).
- No spread, fees or fills. Intraday spread cost has not been measured. Half the SIP alerts rose, so there is little margin for cost.

## Is there a formula change?
No. First alerts on SIP were split by time of day, extension (approximated), move from the prior close, price, dollar volume, trigger type and 1m bar coverage, comparing the first five sessions with the last four.

- Time of day: the first 45 minutes was −0.68% in the first five sessions and +0.50% in the last four.
- Price under $5: −1.04% then +0.24%.
- Already up 20% or more: −2.56% then +0.11% (23 alerts). Weak in both halves on the mean; too few to act on.
- Trigger type and the other splits: no group was clearly good or bad in both halves with a useful sample.

Many splits were tried on few sessions, so even a split that agreed could be chance. A filter chosen from these numbers would be fitted to noise.

## Limits
- A stand-in for Thinkorswim, not Thinkorswim: it matched TOS in the three replayed mismatches of 2026-12-22/23, no more than that.
- The symbol list came from MCC's IEX-based scanner. A consolidated scanner would pick others.
- 12-day span, one market period. Alerts in the last hour are not scored at 60 minutes.
- The extension split uses its own VWAP/ATR approximation, not the engine's value, so it says nothing about the 2.00 ATR block.

## Recommendation
Keep the formulas unchanged. To decide with more confidence, measure more past sessions (needs a symbol list that uses only information available at the time) and keep counting live sessions.
