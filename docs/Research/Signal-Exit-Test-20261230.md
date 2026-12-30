# READY entry with sell-signal exits: results (2026-12-30)

Scored by the rules written before the run: `Signal-Exit-Test-Plan-20261230.md`. Research only. No formula change.

Buy at the next minute's open after the first READY alert; sell at the next minute's open after the sell signal. No stop, spread or fees.

## Verdict: not shown, all three versions

| 24 sessions, 2026-11-02 to 12-07 | B: TOS `SELL` (primary) | A: TOS `PREPARE TO SELL` or `SELL` | C: MCC held sell | Pass mark |
|---|---|---|---|---|
| Scored trades | 779 | 785 | 785 | |
| Typical trade (median of daily medians) | -0.33% | -0.18% | -0.04% | +0.20% |
| Days positive | 4 of 24 | 2 of 24 | 6 of 24 | 60% |
| Mean | +0.33% | +0.05% | -0.05% | above 0 |
| Against SPY | -0.29% | -0.12% | -0.03% | above 0 |
| Winning trades | 33% | 31% | 44% | |
| Median minutes held | 26 | 9 | 3 | |
| Worst trade | -14.8% | -10.4% | -10.1% | |
| Resampled 90% range of typical | -0.46 to -0.16% | -0.27 to -0.10% | -0.10 to 0.00% | |

- B halves: typical -0.21% and -0.37%; mean -0.09% and +0.76%. B's positive overall mean comes from a few large winners in the newer half.
- Nine counted sessions (reported separately): typical B -0.22%, A -0.14%, C -0.02%; means -0.28%, -0.19%, -0.10%.
- Unscored for a missing fill bar, 24 sessions: B 22, A 16, C 16.

## Check of the rebuilt Thinkorswim rules
On 2026-12-29 SIP bars the rebuild shows `PREPARE TO SELL` on ALOY 08:38 and VELO 08:51 AZ and not on the bar before, as the operator's screenshots did. Two points are not a full parity test.

## Limits
- Entries are MCC's READY on rebuilt stock picking, not Thinkorswim's own READY bars.
- A person would not fill exactly at the next minute's open; spread and fees are not deducted.
- A sell limit left unfilled, and a stop, are not modelled.
- One season, standard-time sessions only.

Run note: the plan said after 14:00 AZ; it was run about 08:57 AZ because it used only saved bars (no data requests) and took about a minute.
