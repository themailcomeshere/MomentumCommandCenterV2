# Scan D re-evaluation → MCC Scan (2026-12-14)

Operator request 2026-12-14: analyze Scan D, update its rules, and name it "MCC Scan".

## Rule

| | Scan D (before) | MCC Scan |
|---|---|---|
| Last price | $3–500 | $3–500 |
| Day volume (consolidated) | ≥ 250,000 | ≥ 250,000 |
| % change from prior close | ≥ +2.99% | ≥ +5% |

## Method

`python scripts/validation/scan_d_study.py <cache-dir>`: 11 sessions, 2026-11-30 to 2026-12-14, the symbols MCC's scan log held. Entry = next IEX 1m bar open after a symbol first meets the rule; no fills or costs. Earlier block = 6 sessions, held out = 5. **The volume minimum is not applied** (no point-in-time consolidated volume is logged for unflagged symbols), so list sizes are larger than live.

## Results (earlier / held out)

| Rule | Names per day | Median +60 min | Median to close | Ran +5% | Fell 5% |
|---|---|---|---|---|---|
| ≥ +2.99% (D) | 410 / 294 | +0.11 / −0.15 | −0.15 / −0.29 | 12% / 11% | 9% / 18% |
| ≥ +5% (chosen) | 242 / 160 | +0.17 / +0.00 | −0.18 / −0.23 | 17% / 16% | 13% / 25% |
| ≥ +10% | 87 / 58 | +0.55 / −0.13 | +0.00 / −0.54 | 28% / 28% | 29% / 37% |

- **No tested filter gave a reliably positive typical result.** Also tested: price floor 5/10/20, % change caps 10/15/30, above VWAP, up from open, IEX coverage, IEX dollar volume, ≤ 2 ATR from VWAP, time of day.
- Stocks that peaked at least 20% up (391 symbol-days): flagged 352 at all three thresholds; median further rise after entry 5.9% (2.99 and 5) and 5.7% (10).
- An IEX dollar-volume gate ($250,000 in 30 min) improved the medians a little but, replayed on 2026-12-14, would have blocked AIOK, VOGX and YAAS. Not adopted.
- Real READY alerts 2026-12-07..14, first per symbol per day, by % change at the alert (median to close): under 3% −0.15 (n=52), 3–5% −0.21 (n=47), 5–10% +1.05 (n=28), 10%+ −1.41 (n=18). Small groups. This is why 10% was not chosen.

## Replay on 2026-12-14 (price and % test; time AZ)

ESYN 08:21 $3.15, YAAS 08:21 $3.19, MSAI 07:35 $3.95, AIOK 08:09 $7.33, VOGX 07:59 $13.42, RPGL 07:54 $23.35, CNEY 08:41 $3.06. Live flagging also needs day volume ≥ 250,000 (RPGL traded 114,000 all day) and a completed IEX 5m bar from the last 10 minutes.

## Limits

11 sessions; several filters compared on the same data; universe is MCC's screener lists, not the whole market; IEX prices.
