# Kickoff prompt 2 (after the Phase 1 gate)

The owner has read `docs/BLOCKERS.md`, ADR 0001 and `docs/SPEC_QUESTIONS.md`
and decided. `docs/SPEC.md` has changed: read all of it again, especially the
new section 1a (two modes), the changed R1.3, R1.4 and R5.3, and tests T16 to
T20. Re-read `CLAUDE.md` too (new memory rule). Then work through the stages
below without waiting for input, keeping `docs/STATUS.md` current.

Answers to your questions:
1. Build the plugin. Basic mode is what your spike started; its three
   accepted exceptions are in R7.4. Everything else your report listed as
   missing is now required of the plugin (R7.4), with the fails-alone rule
   (R7.5). Full mode uses FUSE (R7.3). No upstream requests, no patching.
2. Count and report tests per mode as T16 says.

The sandbox may have been moved into a VM since you last ran. If you have no
earlier conversation, `docs/STATUS.md` and git are your memory; tools you
installed and things you built under `/tmp`, `/opt` and `/usr` were carried
over, but check before relying on them.

## Stage A - Close out the library
Finish what you were doing in `src/ArchiveFolders.Core` (edge tests, T15
runner, `docs/DEPENDENCIES.md`). Commit.

## Stage B - Basic mode (buildable in this sandbox now)
- ADR 0002: the Basic-mode design, building on the spike. Cover: how item
  addresses survive a port or base-URL change (R7.6); how each gap from
  BLOCKERS B2, B5 and B6 is closed with public APIs; how each of those is
  isolated so it can fail alone (R7.5); how entries are removed on archive
  removal, on disable and on uninstall.
- Implement it as the real plugin from the official template, with the
  settings page (mode and reason, per-format status, per-feature status).
- Implement the acceptance suite and run it in Basic mode until green,
  fixing the plugin and never the tests.

## Stage C - Full mode, as far as this sandbox allows
- Check for FUSE: `ls -l /dev/fuse`. If the device is there, the owner has
  provided it: install the user-space part if missing
  (`sudo apt-get install -y fuse3`) and run the Full-mode tests for real,
  mounting as an unprivileged user the way a real Jellyfin service would. If
  the device is absent, Full-mode tests are "not run" (T16).
- ADR 0003: the Full-mode design. Cover: which FUSE binding or helper and its
  licence; one view per library folder; in-place view versus a separate path
  and what the server's user is allowed to mount; start-up ordering against
  the first scan; unmount on shutdown, disable, uninstall and crash; what a
  scan does while the view is down; open-archive limits; SELinux and Docker
  notes for users.
- Implement the filesystem layer on the finished library so that its
  operations (list, stat, open, read at offset) are tested without a mount
  against every fixture variant, and the mount layer is as thin as possible.
- Implement mode selection, stickiness and the notices (R7.1, R7.2).

## Stage D - Package and report
Package as before. `docs/REPORT.md`: results per mode, measured start and
seek times per format, memory and disk use, every limitation, and the list
of Full-mode tests still "not run" with what is needed to run them. Leave
the test server running. For the web client: build it only with nothing else
running; if it is killed twice, run the server without it and say so.

Stop with a ten-line summary that starts with the pass, fail and not-run
counts for each mode.
