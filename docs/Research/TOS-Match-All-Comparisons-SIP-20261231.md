# All 17 TOS comparisons replayed on consolidated data, 2026-12-31

Question: on the bar MCC alerted on, does MCC's engine agree with the Thinkorswim (TOS) 1M chart if it reads consolidated (SIP) bars instead of IEX? Operator "Yes, replay all" 2026-12-31. Times are AZ standard, by bar start.

**Answer: on SIP it agrees on 15 of 17 (88%). On IEX it agreed on 9 of 17 (53%).**

## Method
- `HistoricalDecisionReplayService`, current code, run on MCC's stored IEX bars and on delayed SIP 1m bars (22 days, request end at least 16 minutes old, offline, not stored), with 5m bars built from the SIP 1m bars.
- "TOS ready" is the recorded comparison result: a match means TOS was READY on MCC's bar.
- The IEX replay was READY on all 17 of MCC's alert bars, so it reproduces what MCC did.
- Code: `scripts/validation/tos_parity_replay/`.

| Date | Symbol | Bar | TOS ready | MCC on IEX | MCC on SIP | SIP agrees |
|---|---|---|---|---|---|---|
| 12-22 | NUAI | 07:58 | yes | yes | yes | yes |
| 12-22 | USAR | 07:50 | no | yes | yes | **no** |
| 12-22 | SQQQ | 13:16 | no | yes | no | yes |
| 12-23 | EROC | 08:06 | no | yes | no | yes |
| 12-29 | ANT | 08:17 | no | yes | no | yes |
| 12-29 | USAR | 08:30 | yes | yes | yes | yes |
| 12-29 | UAMY | 08:30 | yes | yes | yes | yes |
| 12-29 | RGTI | 08:35 | yes | yes | yes | yes |
| 12-29 | IONQ | 08:35 | yes | yes | yes | yes |
| 12-29 | ALOY | 08:37 | yes | yes | yes | yes |
| 12-29 | VELO | 08:51 | no | yes | no | yes |
| 12-29 | MRVL | 13:37 | yes | yes | yes | yes |
| 12-31 | SOXS | 07:47 | no | yes | no | yes |
| 12-31 | DRAM | 08:05 | yes | yes | yes | yes |
| 12-31 | PURR | 08:05 | no | yes | no | yes |
| 12-31 | EH | 08:41 | yes | yes | yes | yes |
| 12-31 | BB | 08:41 | no | yes | yes | **no** |

- All 9 matches stay matches on SIP. 6 of the 8 mismatches resolve.
- BB: SIP is READY on 08:40 and 08:41; TOS was READY on 08:39 and 08:40. Not explained.
- USAR 12-22: SIP triggers at 07:47 (as TOS did, and as the 2026-12-23 replay found) and again at 07:49. The recorded TOS reading for 07:50 was marked "inferred" at the time and was never confirmed by hovering the bar.

## Limits
- These are the bars MCC on IEX alerted on. MCC on SIP would alert on a different set of bars, and agreement there is not measured.
- 17 cases. 88% is under the 90% mark, and fewer than the 20 required.
- Agreement with TOS says nothing about profit. On consolidated data the 24-session test still missed the typical-result mark (+0.10% against +0.20%).
- No formula, setting, or recorded count changed.
