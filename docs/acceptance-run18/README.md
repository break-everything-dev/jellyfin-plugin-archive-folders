# Acceptance run 18 (2026-12-11 07:44-11:45) - superseded, kept as a record

Whole suite, both modes, nothing else running. Summary: Basic 27 pass / 1 fail / 0 not run;
Full 27 pass / 3 fail / 0 not run.

Why it is not the official run:
- **T13, both modes:** the suite still judged peak memory against "+256 MB", which SPEC T13
  (owner decision 2026-12-09) no longer makes a criterion. Basic failed on that alone (1268 MB
  against 658 MB; every other T13 criterion passed). Fixed in the suite after this run.
- **T13, Full:** the harness crashed. It read an ordinary film's original through the film's
  view path, which serves only the server (item 3, R7.3), so EACCES. The plugin behaved as
  specified; the harness now reads originals from the real folder.
- T6 and T20 in Full mode fail on the plugin folder deleted by hand (blocker B7), as in run 17.

No plugin code changed between this run and run 19; only the suite (T13 verdict, original paths).
