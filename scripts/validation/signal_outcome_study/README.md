# READY signal-outcome study harness

Offline study for `docs/Research/Signal-Outcome-SIP-vs-IEX-20261229.md`. Not part of the solution or the app.

To rerun: copy this folder outside the repository, rename `outcome.csproj.txt` to `outcome.csproj`, point its project reference at a copy of the API project, `dotnet build -c Release`, run the dll (all sessions), then run it with `features`, then `python -I score.py` and `python -I separate.py` in the output folder. Requests delayed SIP and IEX bars (CLAUDE.md, operator "Yes, measure it" 2026-12-29). The downloaded bars and per-alert rows are Alpaca data and are not committed.
