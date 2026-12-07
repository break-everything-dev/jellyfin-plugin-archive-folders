# Kickoff prompt 3 (Full mode, in the VM)

The owner has read `docs/REPORT.md` (acceptance run 10). Good work, and thank
you for reporting the failures and your own mistakes plainly.

The sandbox has been moved into a VM and now has FUSE. You have no earlier
conversation here: `docs/STATUS.md`, `docs/DECISIONS.md` and git are your
memory. `docs/SPEC.md` has changed again (R5.4, R5.7, T11, T13): read it in
full, and `CLAUDE.md`. Then work through the stages below without waiting
for input, keeping `docs/STATUS.md` current.

## Owner answers (record them in DECISIONS.md)

- **Question 5 (token in the server's logs):** take your option (a), now in
  R5.7. On Linux accept connections only from the Jellyfin process and its
  ffmpeg/ffprobe children, with the token as the second factor; if the peer
  cannot be determined, fall back to the token and log one warning; other
  platforms keep the token alone. Not option (b). Add tests for it, and say
  in the user guide that the server's logs contain the token and are private.
- **Question 6 (T11 method):** yes. The method is now written into T11:
  discard one warm-up scan, five alternating pairs, compare medians.
- **T13 memory:** the 3-library plain control was the owner's mistake in the
  test, not yours; T13 now requires a plain control of the same shape. For
  the remaining gap, try these in order and measure after each:
  1. Run the plugin's own image work for archive items (trickplay, screen
     grabs) one item at a time.
  2. On Linux with glibc, return freed memory to the system after bursts of
     work (`malloc_trim`), isolated so that it fails alone (R7.5) and does
     nothing on other platforms.
  Keep trickplay on by default. Do not ask users to set environment
  variables as a requirement; you may mention `MALLOC_ARENA_MAX` in the user
  guide as an optional tip. If T13 still fails after this, report it as
  failing with the numbers. Do not loosen the test.
- **Your interpretations of T6, T15 and T17:** accepted as written in
  DECISIONS.md.
- **Slow formats (large tar.bz2, tar.xz, 7z):** accepted for now as the
  price of using no disk cache. The user guide must say so plainly, with the
  measured numbers. Improving them is Stage 4, after Full mode.

## Stage 1 - Check the move
- Confirm what survived: the built server and web client, ffmpeg, fixtures
  (regenerate if missing), T15 data, the local NuGet feed. Re-run the unit
  tests. Run treeguard on the fixtures.
- Confirm FUSE: `ls -l /dev/fuse`; install the user-space part
  (`sudo apt-get install -y fuse3`); make one trivial mount and unmount as
  the unprivileged user that will run the test server. If the container
  refuses mounts, stop Full-mode work, write exactly what failed and the
  kernel message into `docs/BLOCKERS.md`, and carry on with Stage 3.

## Stage 2 - Full mode for real
- Run the Full-mode acceptance tests. Fix the mount layer and
  `FullModeService` until they pass, never the tests.
- R7.3 in particular: one view per library folder; in place where the
  server's user may mount, otherwise the exact one-time step shown to the
  owner; up before the first scan; removed on shutdown, disable and
  uninstall, and after a crash of the server.
- Measure and report what a scan does to items and watch state while the
  view is down, and prevent loss if a public API allows it.
- Mode selection and stickiness (R7.1, R7.2), with FUSE present and with it
  made unavailable.
- Archives never modified: T4-untouched, strict, in Full mode too.
- Timings and memory in Full mode beside the Basic-mode figures.

## Stage 3 - Basic mode follow-ups
- The answers above: the peer check, the new T11 method, the T13 control
  and the two memory measures. Re-run the whole suite in both modes as the
  new official run.

## Stage 4 - If everything above is green or honestly reported
- In this order, each measured before and after: a faster bzip2 decoder; xz
  block seek points; LZMA2 chunk seek points.

## Stage 5 - Report
Rewrite `docs/REPORT.md` for both modes in the same form as the last one,
update the user guide, package, and leave the test server running on :8096
with both a Basic-mode and a Full-mode library set if one server can show
both, otherwise Full mode. End with a ten-line summary that starts with the
pass, fail and not-run counts for each mode.
