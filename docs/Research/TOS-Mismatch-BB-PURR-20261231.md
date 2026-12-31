# BB and PURR mismatches, 2026-12-31

MCC's engine replayed minute by minute on two sources: the IEX bars MCC stored, and delayed consolidated (SIP) 1m bars (request end at least 16 minutes old, offline, not stored), with 5m bars built from them. Times are AZ standard time. Code: `scripts/validation/tos_parity_replay/`.

The IEX replay reproduced both of MCC's alerts on the same bars (BB 08:41, PURR 08:05).

| Stock | MCC live (IEX) | Replay on SIP | TOS 1M | Reading |
|---|---|---|---|---|
| PURR | READY on 08:05 | 5M permission NO from 08:02 to 08:07, no READY | permission NO, WAIT | IEX data caused the alert |
| BB | READY on 08:41 | READY first on 08:40, still ready on 08:41 | READY on 08:39, expired on 08:41 | IEX put the signal one minute later; on SIP the 08:40 alert would have matched |

- BB on IEX: 08:40 was only a candidate; the trigger came on 08:41.
- BB on SIP is still one bar later than TOS (08:40 against 08:39). Not explained; no difference in TOS's own bar values was available to compare.
- SOXS the same day also traced to IEX data (`TOS-Mismatch-SOXS-20261231.md`).

## Limits

These cases were picked because they mismatched. Replaying only mismatches cannot show how many current matches would become mismatches on SIP, so it does not give a SIP match rate. No formula was changed.
