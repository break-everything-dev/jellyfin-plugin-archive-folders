# Acceptance run 20 (2026-12-11 16:19-20:20) - the official run for kickoff 5

`scripts/acceptance/run.sh`, both modes, both configurations, nothing else running.
Basic 28 pass / 0 fail / 0 not run; Full 28 pass / 2 fail (T6, T20: blocker B7) / 0 not run.
treeguard verify after the run: OK on plain (23), archived (544), edge (27).
Per-variant timing tables: `python3 scripts/acceptance/timing_table.py docs/acceptance-run20/Full-T3_timings.json`.
