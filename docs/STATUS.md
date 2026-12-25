# Status

## 0.1.2.0 (2026-12-25) - ready to release
Security fix for names in item paths (Basic mode), folders that are away, crashes and power cuts,
settings checks, a reworked settings page, repeatable builds and a release workflow (DECISIONS
2026-12-24 and 2026-12-25, REPORT_0.1.2.md). Acceptance suite: Basic mode 28 of 28; Full mode all but
T6 (second half) / T20 (B7, unchanged). Extra tests and power cuts on GitHub's build of the release
commit (md5 35a37ff25030678323cd0c25a8776afd): all pass. Next: run the Release workflow with 0.1.2.0.
Known, not fixed: as for 0.1.1.0 below; a server killed by force under load in a container where it is
not root (ADR 0004 section 7).

## 0.1.1.0 (2026-12-17) - published
Done (DECISIONS 2026-12-17, ADR 0007 and 0008,
REPORT_0.1.1.md): every library type tested (scripts/extra-tests), opt-in download tweak, "Mode
for all libraries", Force Basic also for partly switched libraries, logo. Acceptance suite on the
0.1.1 code: all pass except Full T6 (second half) / T20 (B7, unchanged); Basic lifecycle rerun
after the harness fix for the logo address (package.sh serves it). Package
dist/archive-folders_0.1.1.0.zip (md5 53f0f7ef597e546d32994a3d26026fbf). Next: push,
create release v0.1.1.0 with the zip, then the manifest entry for 0.1.1.0 goes live.
Known, not fixed: Basic-mode metadata gaps (photo/epub details, lyrics, extras, CD1/CD2), film
versions not grouped (both modes), distro ffmpeg turns off external streams, per-library modes
can overlap on one folder.

Last updated: 2026-12-11 (round 5)

## Phase (round 5) - Last updated 2026-12-11
SPEC.md changed 2026-12-11: new T22, R7.3 five points, T13 a figure.
Done (commits 77dc730..f245dc1, each with a failing-first test where code changed):
- Item 1 + correction: write/O_TRUNC/O_APPEND/O_CREAT opens are changes; archive-owned handle truncate
  refused; recovery files archive-owned only beside an archive (ADR 0004 §3).
- Item 2: links (ADR 0005), checked against the R7.3 outcome (chains, loops, renames) - 11 mounted tests.
- Item 3 reworked (ADR 0006): caller check only in open/create/path changes; thread id -> server via
  /proc/<srv>/task/<id>; 0 and unreadable refused; experiment docs/review5/item3-fuse-caller.txt; no notice
  file; host child-identification check makes Full mode unavailable with a reason.
- Item 4: env switches removed; listener tested with a real child (listener_probe.c), T8 with a server
  copy without LzmaStream. TestFailFeatures also removed (T22); T17 uses scripts/acceptance/faulthook.
- Item 6: workers max(16, 2 x cores), 1 idle; SlowSeekTests (4 workers stalled 7.4 s).
- Item 7: stock server also answers 500 for a read-only file; documented, no code.
- Item 8: guide says x86-64 Linux in the mode table.
- Item 9: names differing only in case (CaseTests).
- Suite: T22 (a-d), R7.3-identity (item 5), T17 via startup hook.
- Full trials (not official, 2026-12-11): T17, T22, R7.3-identity PASS after fixes (commits 3ffb2b5,
  6cb5143): IdentityCarry set Likes after Rating (rewrote Rating to 10) - fixed, carries Rating only;
  fault hook re-entry overflowed the stack; T22 harness gaps (wait after switch, control copy, links
  counted as bytes). Basic trials: T1, T8, T17, T22, R5.7-listener PASS after harness fixes (unit tests
  need FUSE even in the Basic pass; probe percent-encodes; T17 clean baseline per feature, DECISIONS).
- Threads re-measured at the cap: 26/42/102 for 1/10/40 views (docs/review5/item6-stall.txt).
- Runs 18 and 19 kept as records (docs/acceptance-run18, -run19; READMEs: harness issues only).
- OFFICIAL RUN 20 (2026-12-11 16:19-20:20): Basic 28 pass / 0 fail; Full 28 pass / 2 fail (T6, T20 =
  blocker B7, unchanged). docs/acceptance-run20. treeguard OK after the run.
- REPORT.md rewritten for round 5 (run 20). Package dist/archive-folders_0.1.0.0.zip sha256 5104ff85...
- Main server /var/tmp/acc/main RUNNING on :8096 in Full mode (94/94 libraries, 94 views).
Round 5 is DONE. Open: B7 (SPEC_QUESTIONS 8); view lag up to 1 s (REPORT item 3).

## Phase (round 4: Full mode with separate views)
Last updated: 2026-12-08. Read docs/adr/0004-separate-views.md.

- Stage 1 (design): DONE. ADR 0004; measurements in docs/bench/2026-12-08-repoint-*,
  -view-down-alternatives.json (scripts/experiments/repoint.py, view_down.py, no plugin).
  Decisions in DECISIONS (2026-12-08). SPEC_QUESTIONS 8 opened (R5.3 vs R7.3).
- Stage 2 (build + test): IN PROGRESS.
  Done (commits 6e78237, 4ba70c6 and the next):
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
  6. Suite reworked (commit 01bcc5d): full_on() = administrator turns Full on after scans (server.full);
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
- Stage 3: DONE. DEPENDENCIES provenance + licence (fb417e7). Measurements (0d8b5ab):
  docs/bench/2026-12-08-full-measure.md (+ json): memory 100/400/1600 films per mode, 1 helper
  for any number of views (threads grow ~5/view), view 217 MB/s vs direct 750-800 MB/s.
- Stage 4: DONE. Official run 17 (docs/acceptance-run17): Basic 19/20 spec pass (T13 fail),
  Full 18/21 (T6, T13, T20 fail), extras all pass, 0 not run; treeguard OK. REPORT.md rewritten,
  user guide updated, package dist/archive-folders_0.1.0.0.zip (sha256 2df5358d...), main server
  on :8096 in Full mode with separate views (94/94 libraries, 94 views).
- Open: T13 memory (both modes), Full T6/T20 deleted by hand (SPEC_QUESTIONS 8),
  view throughput ~3.5x below direct, threads per view untuned, status line wording.
