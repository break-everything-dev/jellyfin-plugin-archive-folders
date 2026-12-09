# Run 16 (2026-12-08/09): superseded by run 17

A complete run of both modes, kept as a record. Not the official result, for these reasons (all in
DECISIONS, 2026-12-08):
- Basic T13 and Full T13: the "extracted media copies" criterion found my own leftover test data
  in /var/tmp (Stage 2/3 experiments) and T21's scratch copy. Both T13 rows fail on memory
  anyway.
- Full T4-untouched and Full T15: harness gaps. Item paths below a separate view were not mapped
  back to their real folder. The fixtures verified unchanged.

Fixes before run 17: my data deleted; T21 removes its scratch copy; the suite maps view paths to
real paths in T4-untouched/T3 pairing and in T15's two rules. No plugin code changed.
