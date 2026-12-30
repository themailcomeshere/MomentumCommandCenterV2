# READY signal-outcome study harness

Offline study for `docs/Research/Signal-Outcome-SIP-vs-IEX-20261229.md`. Not part of the solution or the app.

To rerun: copy this folder outside the repository, rename `outcome.csproj.txt` to `outcome.csproj`, point its project reference at a copy of the API project, `dotnet build -c Release`, run the dll (all sessions), then run it with `features`, then `python -I score.py` and `python -I separate.py` in the output folder. Requests delayed SIP and IEX bars (CLAUDE.md, operator "Yes, measure it" 2026-12-29). The downloaded bars and per-alert rows are Alpaca data and are not committed.

## Extended run

`extended/` holds the harness and scorer for `docs/Research/Signal-Outcome-Extended-20261229.md`. Set up like the first study with `extended/Program.cs`; it skips sessions whose `alerts-{date}.jsonl` exists, so it can be resumed. Run `python -I score.py` in the output folder.

## Sell-signal exits

`exits/` holds the harness and scorer for `docs/Research/Signal-Exit-Test-20261230.md`. It reads the extended run's saved `alerts-*.jsonl`, `one-*.txt` and `five-*.txt`: run the dll with that folder as the argument, then `python -I score.py`. `check <symbol> <date>` prints the rebuilt Thinkorswim sell states for comparison with a chart.
