# TOS 1M comparison mismatches replayed on SIP 1m bars (2026-12-23)

Question: are the three MCC/TOS mismatches caused by the IEX feed or by MCC's rules?

**Answer: the feed. With SIP 1m bars, MCC's own engine agrees with Thinkorswim on all three.**

## Method
- Operator decision 2026-12-23 ("Yes, allow it"): delayed SIP 1m bars (request end at least 16 minutes old), read offline for this diagnosis.
- Same engine (`HistoricalDecisionReplayService`), run twice per minute: stored IEX 1m bars, then SIP 1m bars (`adjustment=raw`). 5m bars stayed IEX in both runs.
- Harness outside the repository, on a filtered copy of the bar store. The live store was only read.
- Times are AZ standard, by bar start.

## Results
| Case | TOS | MCC on IEX (live) | MCC on SIP |
|---|---|---|---|
| USAR 2026-12-22 | READY on the 07:47 bar | First READY on the 07:50 bar | READY on the 07:47 bar |
| SQQQ 2026-12-22 | No READY | READY on the 13:16 bar (1.87 ATR) | No READY 13:14-13:18; 13:16 reads 2.07 ATR (blocked) |
| EROC 2026-12-23 | No READY | READY on the 08:05 bar (1.92 ATR; 1.50 on 08:06) | No READY 08:01-08:07; 2.78 and 2.74 ATR on 08:05 and 08:06 |

## What differed
- Volume: a SIP minute carried roughly 16 to 100 times the IEX volume in the USAR case, and IEX minutes on EROC and SQQQ were a few hundred to a few thousand shares.
- SQQQ and EROC: IEX session VWAP was higher (41.176 vs 41.147; 8.115 vs 8.051), which made the IEX extension read lower.
- USAR: small price differences on the 07:47 bar flipped 1M structure.

## Limits
- Three cases, all chosen because they mismatched. This says nothing about how often the feeds disagree.
- The 2026-12-03 study (`IEX-vs-SIP-1m-ATR-Extension-20261203.md`) found the 2.00 verdict agrees on 95% of eligible minutes overall. READY moments can sit near the line, where agreement is lower.
- NUAI (the one match) was not replayed.
- No rule changed.
