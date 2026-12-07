# Status

Last updated: 2026-12-07 (session 3: owner decision, kickoff 2)

## Phase
**Kickoff 2, Stage B/C: acceptance suite iterations (run 3 in progress, 2026-12-07). Stage D next.**

Done and verified:
- Plugin, Basic mode: see DECISIONS for every feature. T2-style comparison 84/84 libraries equal
  (fullrun, all features on).
- Stage C: ArchiveView tested without a mount (all variants); libfuse3 mount layer and
  FullModeService written, never run (no FUSE). ADR 0003.
- Suite run 1: T1, T2 PASS; T3, T7, T16 FAIL. Run 2: T2, T3, T7, T16, T18 PASS. Fixes for every
  run-2 failure are committed (DECISIONS "run 2 follow-up").

Next:
1. Acceptance run 5 (after 2f9417d). Run 4: Basic 10 pass / 10 fail; fixes since: T7 harness wait,
   T17 replace-all clearing (verified on main: zip-store and tar equal plain after replace-all),
   assembly version (T5/T10 Disable 404), token re-login (T9/T19 401), T13 KeyError, T17 moved last
   (it changed plain items that T8-T2 then compared). T6/T10/T20 did not run (lifecycle crashed at T5).
2. Stage D: REPORT.md (counts per mode, timings from artifacts/acceptance/T3_timings.json, memory and
   disk from T13, limitations, Full-mode not-run list), README, leave the server on :8096 (start
   /var/tmp/acc/main or /var/tmp/jf-dev with all variant libraries), ten-line summary.

In doubt: SPEC_QUESTIONS 3 and 4; T17 interpretation (DECISIONS); T19 watch state after a move while
running (run 2 failed it; states now printed).

Fixtures: /tmp/jf-fixtures (regenerate with scripts/make-fixtures.sh; snapshots re-recorded after
proof of equality except ctime). T15 data: /tmp/t15/sharpcompress.

## Session 2 phase (historical)
**Finished as far as the rules allow.** Gate failed (docs/BLOCKERS.md, ADR 0001); no plugin. Library,
tests, T15 (library level), benchmarks, README, REPORT.md done. Acceptance: 0 pass / 15 fail (all
cannot run without a plugin). Test server left running on :8096 (`/var/tmp/jf-owner`, spike plugin,
plain + SPIKE libraries; password in /var/tmp/jf-admin-password). Waiting on the owner (SPEC_QUESTIONS 1).

If resuming: restart the server with `scripts/acceptance/server.sh start /var/tmp/jf-owner /tmp/spike-plugin`.
Open improvements if the owner wants the library pushed further: faster bzip2 decoder, xz block and
LZMA2 chunk seek points, 7z BCJ filter chains.

## Working rules (owner, after an out-of-memory kill on 2026-12-06)
- One heavy job at a time (build, test run, webpack, server scan); check `ps` first.
- `dotnet build/test/publish -m:1`; xunit runs test collections serially (xunit.runner.json).
- Node heap capped at 2 GB: `NODE_OPTIONS=--max-old-space-size=2048`.

## Task list
- [x] P0 Confirm sandbox (dotnet 10.0.404 / runtime 10.0.15, ffmpeg 5.1.9 system, sudo ok)
- [x] P0 Latest stable Jellyfin = v12.4 (tag 83d0d0e7), NuGet Jellyfin.Controller 12.4.0, net10.0
- [x] P0 jellyfin-ffmpeg 8.1.3-2 in /usr/lib/jellyfin-ffmpeg (GitHub release, sha256 checked)
- [x] P0 Server 12.4 built from source -> /opt/jellyfin-12.4. Restore keeps failing on big nupkgs;
      they are fetched resumably by `/tmp/dl.py --nuget Id Ver ...` into /tmp/nuget-local and
      restore uses `--configfile /tmp/nuget-local.config`. Driver: `nohup python3 /tmp/build-jf.py`
      (retries restore, refetches missing/corrupt packages), log /tmp/jf-build.log.
- [x] P0 jellyfin-web 12.4 built -> /opt/jellyfin-web-12.4 (webpack was OOM-killed at the 6 GiB cgroup cap with the default number of minifier workers; fixed with `taskset -c 0-2`, NODE_OPTIONS 2 GB, script /tmp/build-web3.sh)
- [x] P0 Fixtures: nothing skipped (PATH=/opt/rarwrap:$PATH scripts/make-fixtures.sh /tmp/jf-fixtures); treeguard OK
- [x] P0 T15 archives: SharpCompress test collection in /tmp/t15/sharpcompress (docs/TEST_DATA.md)
- [x] P0 Baseline run (7 items, probed, 6 s scan)  - [x] docs/ENVIRONMENT.md
- [x] P1 docs/RESEARCH_ANSWERS.md
- [x] P1 Spike run: spike/run_spike.py, outputs docs/spike/
- [x] P1 ADR 0001 + gate decision (FAILED) + BLOCKERS.md + SPEC_QUESTIONS.md
- [~] P2 Core library src/ArchiveFolders.Core: done = byte sources, split concat, managed inflater with
      seek points, gzip, own bzip2 (block seek points), xz/zstd via host SharpCompress, memory budget,
      zip (stored/deflate/zip64/split offsets), tar (ustar/gnu/pax), tar.{gz,bz2,xz,zst}, single files.
      7z (own header parser; LZMA/LZMA2 via host SharpCompress), RAR 4/5 (own header parser, stored by
      offset across volumes; compressed via host SharpCompress), split-set detection (partN.rar, .rar/.r00,
      .z01/.zip, .NNN; par2/rev/sfv ignored; missing/truncated piece -> skip with warning), virtual tree
      (ArchiveFileSystem: hostile names, links ignored, collisions, nesting with depth limit 8, switch-off).
      Empty archives skipped with a warning; real folder/file wins over a same-named archive (A3).
      59 unit tests pass serially (peak 365 MB) incl. edge/ (bomb under 64 MB cap, 12-deep cut at 8,
      traversal/symlink/encrypted/corrupt/incomplete-set warnings). treeguard OK.
      T15 (library level): scripts/t15/run.py + src/ArchiveFolders.Probe on the SharpCompress collection:
      76 PASS, 0 FAIL, 28 encrypted skipped, 42 partly unsupported (zip methods/7z filter chains out of
      R3.1 scope), 50 not claimed (arj/ace/zipx/.Z/.lz...). Results docs/T15_RESULTS.md. Fixed on the
      way: 7z empty-stream files, tar hard links, truncated RAR rejected, byte-split archives by content.
      docs/DEPENDENCIES.md done. 62 unit tests pass.
      Benchmarks docs/BENCHMARKS.md (387 MB video): stored/deflate/gzip/zstd/rar meet T3 targets at
      library level; bzip2 (53 s listing), xz (6 s listing) and 7z LZMA2 (3.9 s seek back) miss.
      Fixed: decoder sessions evicted at the memory cap (tar.zst --long failed), 7z input buffered (4.4x).
      Next: T12 at library level (>4 GiB stored, 500 archives), REPORT.md, server on :8096.

## In doubt / findings so far
- Source reading strongly suggests R4 cannot be met with public APIs only (Jellyfin 12.4 binds
  "local item" to "bytes at a real path"; non-file items lose probing in scans, NFO/local images,
  external subtitles, trickplay (TrickplayManager.cs:409), download (Video.CanDownload = IsFileProtocol),
  and are never removed by the server (Folder.cs CanDelete check) -> R5.3 orphans). Spike must confirm.
- Decision pending owner view (SPEC_QUESTIONS): if the gate fails, I continue the unblocked
  host-independent library (spec section 4 "finish everything else") but no plugin feature work.
- SharpCompress RAR code carries the unRAR licence -> never bundled; host copy used.

## Where things are
- Server source: /tmp/src/jellyfin (v12.4), web: /tmp/src/jellyfin-web, template: /tmp/src/template
- Fixtures: /tmp/jf-fixtures ; T15: /tmp/t15/sharpcompress ; rar wrapper: /opt/rarwrap
- Downloader: /tmp/dl.py ; local NuGet feed: /tmp/nuget-local
