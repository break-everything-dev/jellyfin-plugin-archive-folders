# Status

Last updated: 2026-12-08 (session 4, kickoff 3: Full mode in the VM)

## Phase (kickoff 4: Full mode with separate views)
Last updated: 2026-12-09. Read docs/KICKOFF_PROMPT_4.md and docs/adr/0004-separate-views.md.

- Stage 1 (design): DONE. ADR 0004; measurements in docs/bench/2026-12-08-repoint-*,
  -view-down-alternatives.json (scripts/experiments/repoint.py, view_down.py, no plugin).
  Owner answers in DECISIONS (2026-12-09). SPEC_QUESTIONS 8 opened (R5.3 vs R7.3).
- Stage 2 (build + test): IN PROGRESS.
  Done (commits 7c99e41, 4f135f2 and the next):
  1. ArchiveView archive-owned rule + ForWrite/RealPathOf/HoldsArchives, 17 unit tests.
  2. FuseMount read-write pass-through; no auto_unmount; CrashGuard (one /bin/sh for all views,
     restores links); ViewLink (link at V when not mounted).
  3. FullModeService per library: SetFullMode (two-phase switch, IdentityCarry: user data of every
     user + RerouteLinkedChildReferencesAsync), in-place opt-in (user data saved/restored), back on
     off / disable (Tick, SuspendedFolders, resumed on enable) / uninstall / forced Basic.
  4. ModeService: Basic by default, mode per library from library locations, FullAvailable.
  5. API POST /ArchiveFolders/FullMode {Libraries, Full, InPlace}; status has Libraries,
     FullAvailable, ViewsRoot, Switching, LastSwitch, CrashGuard; settings page controls.
  Verified by hand (scripts/experiments/full_switch_smoke.py, full_lifecycle_smoke.py; results
  docs/bench/2026-12-08-switch-smoke.json, -lifecycle-smoke.json): switch on/off carries played,
  favourite, playlist (plain + archive entries) both ways; listener stops when all Full; restart,
  kill -9 (link back in 2 s), disable (30 s) / enable (same ids, watch state), uninstall (views
  folder gone), no server errors.
  6. Suite reworked (commit a3e3cc1): full_on() = owner turns Full on after scans (server.full);
     T1 checks Basic out of the box + FullAvailable; T16 Full = offer, forced Basic switches back,
     sticky, FUSE gone -> error + links; lifecycle disable/enable/uninstall with repointing;
     bucket_control (T6-control row) feeds T6/T20 ignore; T11 arms on an empty library then films
     moved in; T21 new (own server, writable copy, user t21other). Battery config read-only in both.
  7. Partial Full trials 2026-12-08 (not official): T1 T2 T3 T4 T5 T10 T16 T21 T6-control
     R7.3-views-lifecycle PASS. T6/T20 Full FAIL only on the deleted-by-hand case (SPEC_QUESTIONS 8:
     libraries stay at the view links, plain items get new ids, server drops their old trickplay
     folders); the API-uninstall half is clean. Fixed on the way: uninstall switched back after the
     clean-up (library posters left); views switched on had no watcher until restart (library did
     not follow changes in X); trickplay ran for removed items; three harness bugs.
- Stage 3: DONE. DEPENDENCIES provenance + licence (1bc753a). Measurements (0e01ec9):
  docs/bench/2026-12-08-full-measure.md (+ json): memory 100/400/1600 films per mode, 1 helper
  for any number of views (threads grow ~5/view), view 217 MB/s vs direct 750-800 MB/s.
- Stage 4: user guide DONE (9f32ab9). Run 16 complete but superseded (docs/acceptance-run16/
  README.md: my leftover data hit T13's copies check; harness view-path gaps in Full
  T4-untouched/T15; all fixed, no plugin change). OFFICIAL RUN 17 RUNNING since 01:20 (output
  /tmp/claude-1000/s/197943844462/scratchpad/run17.out, artifacts/acceptance/). Then: copy to
  docs/acceptance-run17, rewrite REPORT.md, package (scripts/package.sh 0.1.0.0), start main
  server on :8096 in Full mode (separate views), ten-line summary.
