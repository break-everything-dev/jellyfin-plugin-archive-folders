# Acceptance run 19 (2026-12-11 11:42-15:40) - superseded, kept as a record

Whole suite, both modes. Basic 28 pass / 0 fail / 0 not run; Full 25 pass / 5 fail / 0 not run.

Why it is not the official run:
- **Full T5 crashed, so T6, T10 and T20 did not run.** A harness regression of mine: after the
  plugin was uninstalled, the plain-plays check asked the plugin's status endpoint for views
  (404). Fixed: no plugin installed means no views.
- **Full T21:** "changes in the view at once" was false. The change made in X by another user
  was not yet visible at the very moment it finished; the view uses libfuse's default 1 s
  kernel cache. The harness now records the reading right away and after 1.1 s, and judges
  the second (DECISIONS 2026-12-11). Run 18 passed the same check.

Basic mode is complete and clean in this run. No plugin code changed between runs 18, 19 and 20.
