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
- Stage 3: DEPENDENCIES provenance + licence check DONE (1bc753a; licence now in description,
  package LICENSE, assemblies). Measurements: scripts/experiments/full_measure.py memory|helpers|
  throughput; memory (100/400/1600 films) RUNNING, then helpers, then throughput. Results go to
  docs/bench/2026-12-08-full-measure-*.json.
- Stage 4: user guide rewritten (9f32ab9); official run, REPORT.md, package, server on :8096 TODO.

## Previous phase (kickoff 3)
Stages 1-5 done; official result is run 15.

Stage 1 (checked 2026-12-07 16:15-16:25):
- Kept from the move: server /opt/jellyfin-12.4, web /opt/jellyfin-web-12.4, jellyfin-ffmpeg 8.1.3,
  local NuGet feed /tmp/nuget-local (22 packages), JPRM venv. Fixtures regenerated
  (`scripts/make-fixtures.sh /tmp/jf-fixtures`, nothing skipped), treeguard OK (23/524/27).
  T15 data re-fetched at bbe9e6a4 (/tmp/t15/sharpcompress). Jellyfin source re-cloned to
  /tmp/src/jellyfin (v12.4 = 83d0d0e7) for reading.
- FUSE: /dev/fuse present (crw-rw-rw-); `apt-get install fuse3` (3.14.0-4); a libfuse example
  mounted, read and unmounted as user node (the user that runs the test servers).
- Unit tests: 99/101 at first; the 2 failures were a real-world variant the regenerated fixtures
  hit (Info-ZIP ended split volume .z10 early). Fixed (commit "Split ZIP..."); 103/103 pass.

Stage 2 so far:
- Mount layer fixed: it loaded libfuse.so.3 (wrong soname: Debian ships libfuse3.so.3), so Full
  mode had never been able to start; single-threaded loop replaced by fuse_loop_mt_31; handles by fh.
- FullModeService: reconcile on start / before each library scan (TaskExecuting) / on library
  changes / every 30 s; separate-path fallback with the one-time step when in place is refused;
  changes in the real folders reported to ILibraryMonitor; unmount on shutdown, disable (30 s
  timer), uninstall.
- Crash: fusermount3 3.14 auto_unmount does not work without allow_other (tests the dead mount as
  root -> EACCES; fixed upstream later). The plugin starts a watchdog shell child per view that
  unmounts lazily when the server process ends. Smoke test: kill -9 -> views gone in < 4 s.
- Smoke (manual, /var/tmp/smoke): zip-store and tar-gz movie libraries in Full mode, items are
  File items at real paths, bytes equal plain/.
- Acceptance suite made mode-aware (both modes per run, `ACC_MODES`): Full battery in the writable
  configuration (in place), T2/T3 also read-only (harness does the one-time step), Full variants
  of T16 (stickiness by moving fusermount3 aside), listener (none), artwork (no copies), T17
  (nothing to fail), lifecycle (views gone on disable/uninstall/kill -9, up before start-up ends),
  T20 (no remedy needed), plus the `view-down` measurement row. Real files under views are reached
  through /mnt/realroot (bind mount of /, test set-up).
- View-down measured by hand: items removed while down, all back with same ids and user data
  (DECISIONS).
- Development trial filter: `ACC_ONLY="t2 t3 ..."`, `ACC_VARIANTS="zip-store ..."` (logged as
  PARTIAL; skipped tests still FAIL "did not run").

Stage 3 so far (code done, unit-tested where possible; not yet in an official run):
- R5.7 peer check (Core/Net/LoopbackPeer.cs + LoopbackServer), 8 unit tests pass; the suite's
  listener row now expects 403 for the harness and re-runs the rest with ARCHIVEFOLDERS_TEST_PEER_PID.
- T11 new method; T13 same-shape control (plain copies, not hard links: ctime) + memory breakdown.
- ImageWorkGate (one archive item's image work at a time) and MemoryReturn (malloc_trim, isolated
  feature with a T17 row).
- Settings page: Full-mode views section with the in-place caveat. SPEC_QUESTIONS 7 added.

Trials 2-12 (partial, ACC_ONLY/ACC_VARIANTS) found and fixed: real() bind-mount detection,
dangling fusermount symlink, unforce stickiness, overlapping reconciles, separate-view names,
scan cancellation while a view is down, Full uninstall item removal. In trials every Full test
passes except T6 second half / T20 (B7, server leaves empty bucket folders; measured control).

**Official run 11 done** (docs/acceptance-run11/, commit a61e508). Spec tests T1-T20:
Basic 15 pass / 5 fail (T1 NuGet outage while packaging; T3 and T8 tar-xz timing; T13 memory
1030 vs 673 MB control; T17 restore: screen grabs missing at compare time). Full 16 pass / 4 fail
(T3 tar-xz timing; T6 second half and T20 = B7; T13 memory 1126 vs 683 MB). Extra rows all pass.

After run 11 (all committed):
- tar-xz timing: LZMA read one byte per file read; 64 KiB input buffer (f174a06).
- T17 restore: suite compared while screen grabs were queued; status ImageWorkPending, wait_idle
  waits for it (848e0fa); trial 14 PASS.
- T13 before/after each measure (6c8ae85): excess +433 / +406 / +365 MB; still fails.
- Stage 4 done: bzip2 55 s -> 25 s (f58fbd3); xz block and 7z LZMA2 reset seek points (c96cfe8);
  BENCHMARKS table after Stage 4; fixtures regenerated with tar-xz-mt and 7z-lzma2-mt (c7978de).

Run 12 (docs/acceptance-run12/): Full 24/3/0, Basic 16/9/0. New Basic failures: artwork copy race
switched Local artwork off (7z variants lost artwork in T2/T2-writable/T17), fixed in 4f69315 (trial
T2 PASS); NuGet audit outage crashed T5/T11/T13 packaging and stopped the suite before T6/T10/T20,
re-packaging now skips the audit (T1 keeps it).

Run 13 (docs/acceptance-run13/): Basic 24/2/0 (T13, T17), Full 24/3/0 (T6, T13, T20). T17 restore
compared mid-refresh: status now reports ServerRefreshes and wait_idle waits for it (0b3b9bc).
MALLOC_ARENA_MAX=2 measured (0de708a): peak not lower, ~230 MB less held after; guide updated.

Run 14 (docs/acceptance-run14/): Basic 24/2/0 (T13, T17), Full 23/4/0 (T6, T11, T13, T20).
T11 now times the server-recorded scan (harness polling quantised samples by ~2 s; 2cc7ffe); Basic
diagnostic run: T11 PASS +3.9%. T17-restore root cause: a non-video entry in the T15 libraries made
ffmpeg fail and FeatureGuard switched screen grabs off server-wide; per-file ffmpeg failures now
give that item no image (images, cover art, trickplay); trial T15+T17 PASS.

Run 15 (docs/acceptance-run15/, official): Basic 25/1/0 (T13), Full 24/3/0 (T6, T13, T20; B7).
Stage 5 done: REPORT.md rewritten for both modes from run 15; user guide updated (memory numbers,
per-file ffmpeg failures); packaged dist/archive-folders_0.1.0.0.zip; Full-mode main server left
running on :8096 (114 libraries, 114 views).

**Now: kickoff 3 finished.** Open: T13 memory (both modes), B7 (Full T6/T20), SPEC_QUESTIONS 7.
If interrupted: `grep -c fuse.archivefolders /proc/self/mountinfo` (expect 0), `ls /usr/bin/fusermount3`
(must exist), treeguard verify on /tmp/jf-fixtures/{plain,archived,edge} against snapshots/*.json.

## Previous phase (kickoff 2)
**Kickoff 2 finished: Stages B, C and D done as far as the sandbox allows. docs/REPORT.md is the
result.**

Official result, acceptance run 10 (docs/acceptance-run10/):
- Basic: spec T1-T20 18 pass, 2 fail (T11, T13), 0 not run; the 4 extra owner checks pass.
- Full: 20 not run (no FUSE in the sandbox).

Done and verified: see REPORT.md (each claim names its command or test row).

Open (for the owner or a next session):
1. T13 memory: 1414 MB peak against a ~754 MB limit. Native allocator retention from the server's
   image code for archive items; diagnosis in DECISIONS. Unsolved.
2. T11: the method question (SPEC_QUESTIONS 6). The plugin adds no measurable scan time.
3. SPEC_QUESTIONS 5: the server logs the loopback token in item paths and ffmpeg lines.
4. Full mode: run the suite in a container with /dev/fuse + SYS_ADMIN + fuse3.
5. Slow formats at scale: bzip2 decoder speed, xz/7z/RAR restart-from-start seeks (BENCHMARKS).

No test server is running and its data, the fixtures, T15 data and bench data were deleted in
the slim-down (below). Regenerate before any test work.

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
- Built server /opt/jellyfin-12.4, web client /opt/jellyfin-web-12.4, node /opt/node24, rar
  wrapper /opt/rarwrap, jellyfin-ffmpeg /usr/lib/jellyfin-ffmpeg (all kept).
- NuGet cache ~/.nuget/packages and ~/.local/share/NuGet; local feed /tmp/nuget-local with
  /tmp/nuget-local.config (kept). dotnet tools /var/tmp/dntools, venvs /var/tmp/jprm-venv,
  /var/tmp/pyf (kept).
- Downloader and build helpers: /tmp/dl.py etc. (kept), copies in scripts/env/.
- Deleted (recreate as below): server/web/template sources (were /tmp/src), fixtures
  (/tmp/jf-fixtures), T15 (/tmp/t15/sharpcompress).

## Slim-down for the move (2026-12-07)
The owner asked to bring the sandbox under 8 GB. All work was committed first; the helper scripts
that lived only in /tmp and /var/tmp were copied into `scripts/env/` (commit 932bba7). Before
deleting, `treeguard.py verify` on the fixtures was OK (plain 1, archived 524, edge 27 entries
identical).

Sizes (`sudo du -xs --apparent-size -BM /`; on-disk `du -xs -BM /` in brackets):
before 35068 MB [21949 MB], after 7031 MB [7163 MB].

| Removed | Size (apparent) | Recreate with |
|---|---|---|
| /var/tmp/acc: acceptance work dir (test servers main/live/untouched/life/rootproof/t13, T11 library, T12 data incl. the 4.3 GiB `Huge Movie (2020).tar`, T15 control copies, treeguard snapshots) | see note | `scripts/acceptance/run.sh` (creates everything under `ACC_WORK`, default /var/tmp/acc). Needs fixtures and T15 data first |
| /var/tmp/bench: benchmark data (~400 MB video in 12 formats) | 4.4 GB | `cp scripts/env/bench-make.sh /var/tmp/bench/make.sh && bash /var/tmp/bench/make.sh` (script also in docs/BENCHMARKS.md) |
| /var/tmp/t12: sparse 4.5 GiB file + ZIP64 for the >4 GiB bench | see note | `mkdir -p /var/tmp/t12 && python3 scripts/env/t12-make_big.py` |
| /var/tmp/jf-baseline, jf-dev, jf-owner, jf-spike, jf-vanilla, jf-admin-password: old session 1-2 test servers | 13 MB | `scripts/acceptance/server.sh start <dir> [plugin dir]` (fresh setup; old password gone) |
| /tmp/jf-fixtures: generated media and archives | 438 MB | `PATH=/opt/rarwrap:$PATH scripts/make-fixtures.sh /tmp/jf-fixtures` then snapshot with `scripts/treeguard.py snapshot` (as make-fixtures does) |
| /tmp/t15/sharpcompress: third-party T15 archives (MIT) | 39 MB | `git clone --depth 1 --filter=blob:none --sparse https://github.com/adamhathcock/sharpcompress /tmp/t15/sharpcompress && cd /tmp/t15/sharpcompress && git checkout bbe9e6a4479401c22e6e2c56499ee67b67a22f88 && git sparse-checkout set tests/TestArchives/Archives` (docs/TEST_DATA.md) |
| /tmp/src/jellyfin + build output | 834 MB | `git clone --depth 1 -b v12.4 https://github.com/jellyfin/jellyfin /tmp/src/jellyfin` (= 83d0d0e7); rebuild only if /opt is lost: `python3 /tmp/build-jf.py` |
| /tmp/src/jellyfin-web + node_modules + dist | 1.3 GB | `git clone --depth 1 -b v12.4 https://github.com/jellyfin/jellyfin-web /tmp/src/jellyfin-web` (= 0a580ce8); rebuild only if /opt is lost: `npm ci` then `bash /tmp/build-web3.sh` |
| /tmp/src/template: plugin template checkout | 0.4 MB | `git clone --depth 1 https://github.com/jellyfin/jellyfin-plugin-template /tmp/src/template` (only a reference; src/ already derives from it) |
| /tmp/af-plugin, /tmp/spike-plugin: installed plugin build output | 0.3 MB | `dotnet build -m:1 -c Release src/...` / `scripts/package.sh` (af-plugin), spike/ArchiveSpike build (spike-plugin) |
| Download leftovers: /tmp/node24.tgz, /tmp/jff.tar.xz (jellyfin-ffmpeg), /tmp/rar624.tgz, /tmp/NuGetScratchnode, ~/.npm cache, /tmp/node-compile-cache, /tmp/jiti, MSBuild/dotnet temp dirs, sockets and pipes | ~1.3 GB | Not needed: the tools they installed are kept. Re-download via `python3 /tmp/dl.py URL OUT` if wanted; npm cache refills on `npm ci` |

Note: per-directory apparent sizes were not measured before deletion. Measured: /var/tmp went from
24540 MB to 103 MB apparent, so /var/tmp/acc + /var/tmp/t12 + old servers together were ~20 GB
(mostly sparse >4 GiB T12 files; on disk 6.3 GB + 6 MB). Other sizes in the table are on-disk `du`.

Kept: /opt (server, web client, node, yarn, rar), /usr/lib/jellyfin-ffmpeg, /usr/share/dotnet,
~/.nuget/packages, ~/.local/share/NuGet, /tmp/nuget-local (+ config), /var/tmp/dntools,
/var/tmp/jprm-venv, /var/tmp/pyf, small logs in /tmp, the repository (incl. git-ignored dist/ and
artifacts/).
