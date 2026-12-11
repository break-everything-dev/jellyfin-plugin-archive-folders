# Report: Archive Folders for Jellyfin 12.4

Date: 2026-12-11. Plugin 0.1.0.0, Jellyfin 12.4.0 (built from source, tag `v12.4`), .NET 10,
FUSE 3.14 (Debian `fuse3`). Licence: GPL-3.0-only (`LICENSE`, plugin description, package,
assemblies).

The official result is **acceptance run 20**: `scripts/acceptance/run.sh`, both modes in one run,
nothing else running, 16:19 to 20:20. Its files are in [acceptance-run20/](acceptance-run20/):
summary, results.json, T3 timings per mode, T15 table and the full log.

Runs 18 and 19, also whole runs, are kept as records in [acceptance-run18/](acceptance-run18/)
and [acceptance-run19/](acceptance-run19/). They are superseded because of faults in my harness,
not in the plugin; each README explains. No plugin code changed between runs 18, 19 and 20.

This report covers kickoff 5 and its correction (`docs/KICKOFF_PROMPT_5.md`,
`docs/KICKOFF_PROMPT_5_CORRECTION.md`), against the owner's changed `SPEC.md` (new T22, R7.3's
five points, T13 memory as a figure). Kickoff 4 (Full mode with separate views) is unchanged
and summarised further down.

## Results per mode

| Mode | Spec tests | Extra checks the owner asked for | Total rows |
|---|---|---|---|
| **Basic** | **T1-T20, T22: 21 pass, 0 fail, 0 not run** | 7 pass (T4-untouched, R5.7-listener, R5.4-artwork, T6-control, R5.7-listener-lifecycle, T2-writable, T3-writable) | 28 pass, 0 fail |
| **Full** (FUSE) | **T1-T22: 20 pass, 2 fail (T6, T20), 0 not run** | 8 pass (T4-untouched, R5.7-listener, R5.4-artwork, view-down, R7.3-views-lifecycle, R7.3-identity, T2-writable, T3-writable) | 28 pass, 2 fail |

- The suite's own lines read "Basic mode: 28 pass, 0 fail, 0 not run" and "Full mode: 28 pass,
  2 fail, 0 not run".
- T21 is a Full-mode test. In Basic mode T22 runs only part (d); (a)-(c) are about views.
- T13 now passes in both modes because its memory figure is no longer a criterion (SPEC T13,
  owner decision 2026-12-09). The figure is still measured and is in item 2 below.
- **Archives were never modified.** T4-untouched ran first in each mode, strict, ctime included,
  and passed. T4 passed at the end of each mode. `treeguard verify` after the run gave OK on all
  three fixture trees (23 / 544 / 27 entries).

## What fails or is unproven (read this first)

1. **Full mode, plugin folder deleted by hand: T6 (second half) and T20 fail** (SPEC_QUESTIONS 8,
   blocker B7). Unchanged since run 17.
   - In Full mode the plugin points each library at its view path. When the folder is deleted
     by hand, no plugin code runs. The libraries keep pointing at the view paths, where the
     plugin's links to the real folders stand.
   - Ordinary content therefore stays listed and playable. But the plain films now carry ids
     made from the view path, and the server dropped the trickplay folders of their old ids
     (5 films × 3 paths listed as REMOVED). Nothing was added; the next scan removes every
     archive item cleanly (rows 0, orphans 0, no log errors).
   - To undo it, point the libraries back at the real folders, or reinstall and uninstall. The
     user guide says so. **Uninstall from the Dashboard leaves nothing** (first half of T6
     passes).
2. **Peak memory is well above a plain server** (T13 figure, not a criterion any more):

   | Run | Basic: plugin / control / excess | Full: plugin / control / excess |
   |---|---|---|
   | 17 | 1157 / 670 / +487 MB | 1384 / 699 / +685 MB |
   | 19 | 1350 / 660 / +690 MB | 1256 / 722 / +534 MB |
   | **20** | **1145 / 692 / +453 MB** | **1355 / 706 / +649 MB** |

   - The control has the same 63 libraries with plain files. The plugin's decoder sat at its
     256 MB cap in both modes (`plugin decoder memory peak 256`). The rest is the server's own
     work on what it reads out of compressed archives. Run-to-run spread is large (+453 to
     +690 MB in Basic).
   - The other T13 criteria pass: plugin-owned files on disk 0 MB; data/cache/temp growth
     41.4 MB (Basic) and 40.9 MB (Full) against 53.4 / 53.8 MB on the control; no extracted
     media copies anywhere.
   - Stage 3 (below) showed the part that grows with library size is small when the archives
     are stored.
3. **A view can lag the real folder by up to 1 s** (new finding, run 19).
   - The view sets no FUSE cache timeouts, so the kernel keeps names and attributes it looked
     up for libfuse's default 1 s. A file that another user renamed or removed in X can still
     show in the view for that long if the server looked it up just before.
   - Run 19 saw it once: a change was not yet visible at the moment it finished. Runs 18 and 20
     saw every change at once; T21 now records both readings and judges the one 1.1 s later
     (DECISIONS 2026-12-11). A plain folder has no such lag. I did not try shorter timeouts,
     which would cost every lookup a trip to the plugin.
4. **The view protection has limits I chose to accept** (ADR 0006, R7.3):
   - Anyone may still **list and stat** a view: the correction says never to restrict lookup,
     getattr, readdir or statfs. Names and sizes are visible; contents are not.
   - A **view that is down** is a plain link to the real folder and gives no protection at all
     (user guide, Full mode section: "The views folder is Jellyfin's own").
   - Callers are recognised by the thread id FUSE reports. A process the server's pid namespace
     cannot see is reported as 0 and refused. If the host cannot identify child processes,
     Full mode is reported unavailable with the reason; this host can.
   - **Tested with one outsider program** (the harness, a separate process): T22 (b). I did not
     test a process running as root or a different user against the view.
5. **Throughput through a view is lower than direct** (Stage 3, measured; no test limit applies):
   - 8 GB file, sequential: 214-219 MB/s through a view, 753-817 MB/s direct, about 3.5×
     slower. Every 128 KiB request goes through user space.
   - Random 64 KiB reads: about the same (0.9-1.3 ms against 0.8-1.1 ms).
   - Jellyfin static stream of a 1 GB film: cold 290 MB/s, warm 518-556 MB/s, against
     1047-1196 MB/s from a plain library.
   - Not re-measured after the caller check was added to open (one /proc lookup per open; reads
     are not checked).
6. **Switching a library to Full mode costs about one scan, once.** 94 libraries took 217-231 s
   and the two T15 libraries of large compressed archives 919 s (kickoff 4 figures); T13's 63
   libraries took 146 s in run 19. While a switch runs, scans are cancelled and the settings page
   shows it.
7. **Deleting an archive item through the server returns HTTP 500** (item 7). A stock Jellyfin
   12.4 with no plugin does the same for a read-only file: 500 and "Access to the path ... is
   denied" ([review5/item7-stock-delete.json](review5/item7-stock-delete.json)). There is no
   public API for a plugin to refuse a delete more gracefully, so this is documented, not
   changed. The archive is unchanged.
8. **Server threads still grow with views**, now bounded: 26 / 42 / 102 threads at rest for 1 /
   10 / 40 views (item 6). Each view keeps one worker at rest and grows to at most
   max(16, 2 × cores) under load.
9. **A real plugin bug that kickoff 5's new test found**: switching Full mode on rewrote a
   user's rating to 10. IdentityCarry set `Likes` after `Rating`, and the server's `Likes`
   setter rewrites the rating. Kickoff 4 had listed ratings as "carried in the code but not
   tested"; R7.3-identity (item 5) failed on it first. Fixed (commit 38aaf07): the rating is
   carried and likes follow from it.
10. **Carried over unchanged from earlier reports** (details in the previous REPORT in git and
    [BENCHMARKS.md](BENCHMARKS.md)):
    - **Large compressed files are slow in some formats:** tar.bz2 25.5 s to the first byte;
      7z LZMA2 4.0 s to seek back; one-thread tar.xz 6.5-10 s. There is no disk cache (R5.4).
      T3 passes because the fixture files are small.
    - **Basic mode: the server logs the loopback token** in item paths and ffmpeg command lines
      (run 20: 406 such server lines in the Basic listener test). On Linux the listener serves only
      Jellyfin and its ffmpeg/ffprobe children (R5.7). Full mode has no listener and no token.
    - **Formats not supported** (T15): 50 files in formats the plugin does not claim, 42
      archives partly unsupported (7z BCJ/BCJ2/ARM/PPC/SPARC/Delta filters, PPMd and bzip2
      inside 7z, zip methods 12/14/98), 28 encrypted and 2 others skipped; 76 pass.
    - **Accepted Basic-mode differences** (spec 1a): no Download; other devices stream through
      the server; 22 archive entries stay if the plugin folder is deleted by hand.
11. **My own harness faults this kickoff** (all fixed in the suite, none changed what a test
    requires; DECISIONS 2026-12-11):
    - The suite kept the old T13 memory limit after the SPEC changed (run 18).
    - After item 3, the harness itself was refused when it read originals through view paths
      (T13 in run 18) and, after my first fix, asked a removed plugin for its views (run 19).
    - Fault injection for T17 needed several passes: the hook overflowed the stack on
      re-entry, missed targets loaded later, and could not patch one generic method.
    - The listener probe sent raw spaces (400 for everything) and looked for the wrong file.
    - Unit tests that mount views failed in the Basic pass, which hides FUSE from the server.
    - T17 in Basic compared readings while refreshes were still running; each feature now
      starts from a clean, refreshed library and is judged on a settled reading.

## Kickoff 5: what changed

Each finding was confirmed first and has a test that was seen failing before the fix
(outputs in [review5/](review5/)).

| Item | What I did | Evidence |
|---|---|---|
| 1. Archive writable through a view | Every open goes through `ForWrite`. Write access, O_TRUNC, O_APPEND and O_CREAT count as changes. Truncating an archive-owned handle is refused. Recovery files (.par2/.sfv/.rev) are archive-owned only beside an archive, and `HoldsArchives` agrees (ADR 0004 §3). | ArchiveOwnedOpenTests 11 mounted tests; finding1-before/after, item1-additions-before/after; T22 (a) on the packaged DLLs |
| 2. Links vanish or break | Links are shown as links whose targets lead back into the view, so the server sees what it sees in X; a link never reaches an archive-owned file for writing (ADR 0005). | LinkTests 11 mounted tests (chains, loops, self links, renames); T22 (c): 9 linked films equal a copy control and the real folder, played state carried, deleting linked items removes only the links |
| 3. Views a live window on the media | Views serve the server only (ADR 0006, R7.3's five points). The caller is checked only in open, create and path changes, never in read/write/flush/release/getattr/lookup/readdir/statfs. Server threads are recognised by `/proc/<server>/task/<id>`, descendants at any depth by the parent chain; 0 and unreadable callers are refused. No notice file; the user guide covers backups and a view that is down. | Experiment first: [review5/item3-fuse-caller.txt](review5/item3-fuse-caller.txt) (thread ids, release reports 0, unseen namespace reports 0). ProcessTreeTests, ServerOnlyTests. T22 (b): an outsider can list and stat but every open, change, `rm -rf` and `cp -r` is refused (0 bytes copied, only 3 links), while the server deletes, saves artwork, plays and transcodes |
| 4. Test hooks in shipped code | Both environment switches removed outright, and TestFailFeatures too. The listener is tested through a real child of the server (`listener_probe.c` as its ffprobe); T8 through a server copy whose SharpCompress lacks LzmaStream; T17 through a harness startup hook (Harmony, harness only). | T22 (a): DLLs tested = DLLs packaged (sha256), no switch names; final package scanned again: 0 matches |
| 5. Identity across the switch | New row R7.3-identity: play count, rating, likes, favourite, position, chosen audio and subtitle stream, collection membership, for ordinary and archive films, Full on and off. | Found and fixed the rating bug (item 9 above); passes in run 20 |
| 6. Worker threads | libfuse 3.14 `fuse_loop_cfg`: max(16, 2 × cores) workers, 1 idle; fallbacks where the API is missing. | SlowSeekTests: with 4 workers a lookup waited 7.4 s behind slow xz seeks; with 16 the worst was 42 ms ([review5/item6-stall.txt](review5/item6-stall.txt)). Threads 26/42/102 for 1/10/40 views ([bench](bench/2026-12-11-full-measure-helpers-cap16.json)) |
| 7. HTTP 500 on archive delete | Same on a stock server; documented. | [review5/item7-stock-delete.json](review5/item7-stock-delete.json), user guide |
| 8. x86-64 Linux | Said in the mode table of the user guide. | USER_GUIDE.md |
| 9. Names differing only in case | Different files on Linux: detector keys, set grouping and name collisions are exact. | CaseTests (seen failing first, item9-before/after); T22 (d) in both modes |

Unit tests: Core 155/155, plugin 27/27 (all 27 mount real views), build with 0 warnings.

## Full mode with separate views (kickoff 4, still true in run 20)

- **Out of the box (T1, T16):** every library is in Basic mode and no setting changes. With
  FUSE present the settings page offers Full mode; without it, the page says why not.
- **Turning it on (T16):** 94/94 libraries switched, 94 views up, in place off. Forcing Basic
  switched them all back and refused Full mode while forced. Sticky across a restart. With FUSE
  made unavailable, the libraries stay Full with a logged error and links at the view paths.
- **Separate views (T21):** the real folder is not locked; another user's cp/mv/rm show in the
  view and reach the library without a scan. Ids, metadata, images and watch state are the
  same after a restart, a container restart and an upgrade. The view root holds only empty
  folders. Deleting an ordinary item and saving artwork next to media behave as in the plain
  control. Archive changes through the view are refused. With the view down in each of four
  ways, ordinary films stay listed and playable.
- **Lifecycle (R7.3-views-lifecycle, T5, T10):** disable points libraries back within the 30 s
  check; enable returns them to the same views; uninstall points them back and removes the
  views folder. After kill -9: 12 views → 0, links back, 12 after the restart, mounted before
  start-up completed. The plain library is identical before install, after install and after
  uninstall.
- **View down (view-down):** FUSE removed under a running server: one scan removes nothing;
  views back give the same ids, dates, played state, position, favourite and playlist.
- **Scan cost (T11):** +4.0% in Full mode (13.08 against 12.58 s), +4.4% in Basic
  (13.18 against 12.62 s). The limit is 10%.

## Stage 3 measurements

Full tables: [bench/2026-12-08-full-measure.md](bench/2026-12-08-full-measure.md).

**Memory vs library size** (peak server memory, stored zip films; kickoff 4):

| Films | No plugin | Basic | Full (incl. the switch) |
|---|---|---|---|
| 100 | 390 MB | 369 MB | 391 MB |
| 400 | 391 MB | 386 MB | 426 MB |
| 1600 | 409 MB | 432 MB | 463 MB |

**Helper processes and threads** (re-measured 2026-12-11 at the new worker cap):
- one helper (the crash guard) for 1, 10 or 40 views; no fusermount3 stays running;
- server threads at rest 26 / 42 / 102 for 1 / 10 / 40 views (30 / 65 / 204 before any cap);
- guard killed: a new one 6.1 s later, logged; server killed after that: 0 of 40 mounts left,
  40 links back in 2.0 s.

**Views take no disk space:** the view root is one empty folder per view (T21).

## Timing: T3 through the server (run 20)

Slowest item per class, through Jellyfin (`/Videos|Audio/{id}/stream` with a Range header). All 34
variants meet the targets in both modes, in both configurations, and in T8's rerun.

| Class | Variants | Basic: start / fwd / back max | Full: start / fwd / back max |
|---|---|---|---|
| stored | 10 | 0.038 (7z-split) / 0.017 / 0.038 s | 0.372 (zip-split) / 0.020 / 0.024 s |
| compressed | 15 | 0.818 (tar-xz-mt) / 0.393 / 0.397 s | 0.859 (tar-xz-mt) / 0.367 / 0.023 s |
| nested-stored | 2 | 0.074 / 0.039 / 0.014 s | 0.068 / 0.039 / 0.017 s |
| nested-compressed | 7 | 0.383 / 0.372 / 0.323 s | 0.332 / 0.366 / 0.059 s |

T12: a 4.3 GiB stored tar entry reads at start / past 4 GiB / end in 0.096 / 0.017 / 0.013 s
(Basic) and 0.075 / 0.018 / 0.014 s (Full). 500 small archives give 500 items and no log errors.
The Full stored maximum (zip-split 0.372 s) is one cold start; its median is 0.015 s.
Per-variant tables: `python3 scripts/acceptance/timing_table.py docs/acceptance-run20/{Basic,Full}-T3_timings.json`.

## Owner conditions: status

| Condition | Status |
|---|---|
| Views for the server only (R7.3 five points) | Done (ADR 0006). T22 (b), ServerOnlyTests. Listing and stat stay open by the correction's rule. |
| Opening for writing is a change; recovery files owned only beside an archive | Done (ADR 0004 §3). T22 (a), ArchiveOwnedOpenTests. |
| Links as in X | Done (ADR 0005). T22 (c), LinkTests. |
| Case-only names are different files | Done. T22 (d), CaseTests. |
| One build, no test-only switches; binary tested = binary packaged | Done. T22 (a). |
| T13 memory a documented figure | Reported (item 2). |
| Separate views the default; in place an advanced opt-in, off | Done. T16, T21. |
| Basic out of the box; Full offered with FUSE, turned on by the owner | Done. T1, T16. |
| View paths never move; views take no disk space | Done. T21. |
| GPLv3, one licence; decoder provenance | `LICENSE`; [DEPENDENCIES.md](DEPENDENCIES.md) (Harmony listed as harness-only). |
| Archives-never-modified first in every run | T4-untouched is first in each mode. |

## Deviations and assumptions

- **Packaging:** the suite's repeated re-packaging skips the NuGet audit (`NUGET_AUDIT=false`);
  T1's build and the final `scripts/package.sh` run it. JPRM's "no image" warning is cosmetic.
- **SharpCompress:** compressed RAR, LZMA/LZMA2, xz and zstd come from the SharpCompress that
  ships with Jellyfin and are never bundled. If it is missing, the format is skipped with a
  warning (T8).
- **T17 fault injection** now lives in the harness (`scripts/acceptance/faulthook`, loaded into
  the test server only through `DOTNET_STARTUP_HOOKS`). It throws from the methods that do each
  feature's work; the plugin has no switch for it.
- **The status line wording** says "...; Basic mode for the others" even when no library is
  Basic. Cosmetic.
- **Docker:** Full mode needs `--device /dev/fuse --cap-add SYS_ADMIN` (plus
  `--security-opt apparmor:unconfined` on AppArmor hosts). The plugin never runs anything as
  root.

## Check by hand at http://localhost:8096

- **Server:** the suite's main test server, left running in **Full mode with separate views**:
  94 of 94 libraries, 94 views mounted, no loopback listener (checked through the API after
  the run).
  - Jellyfin 12.4, data in `/var/tmp/acc/main`.
  - If the container restarted: `scripts/acceptance/server.sh start /var/tmp/acc/main`. The
    views come back before the first scan.
- **Login:** user `admin`. The password is random: `cat /var/tmp/jf-admin-password` inside the
  container.
- **Plugin:** Archive Folders 0.1.0.0, Active. Dashboard > Plugins > Archive Folders shows each
  library's mode, the Full mode switch (with the in-place option under Advanced), formats and
  features.
- **Where the views are:** `/var/tmp/acc/main/data/data/archive-folders/views/<code>/<folder>`.
  `grep -c fuse.archivefolders /proc/self/mountinfo` gives 94. Try `ls` there (allowed) and
  `cat` of a film (refused: only the server and its children may read).
- **Libraries:** `Movies plain` / `Shows plain` / `Music plain` and one set per archive variant.
  An archive appears as a folder. Try Download, or play on any client. Turn Full mode off for
  one library on the settings page to try Basic mode.

## Where things are

- [STATUS.md](STATUS.md) (resume point), [DECISIONS.md](DECISIONS.md),
  [SPEC_QUESTIONS.md](SPEC_QUESTIONS.md), [BLOCKERS.md](BLOCKERS.md),
  [USER_GUIDE.md](USER_GUIDE.md), [adr/](adr/) (0004 views, 0005 links, 0006 server only),
  [review5/](review5/) (kickoff 5 evidence), [DEPENDENCIES.md](DEPENDENCIES.md),
  [BENCHMARKS.md](BENCHMARKS.md), [bench/](bench/).
- Plugin zip and manifest:
  - `dist/archive-folders_0.1.0.0.zip` (sha256
    `5104ff855746b9f4478b132b42a402c4c97207974b20b3ed798139694032e96a`: plugin, core library,
    LICENSE, meta.json) and `dist/manifest.json`.
  - Git-ignored; rebuild with `scripts/package.sh 0.1.0.0`.
- Fixtures `/tmp/jf-fixtures`, T15 archives `/tmp/t15/sharpcompress`, test servers `/var/tmp/acc`.
  All are outside the repository and can be rebuilt with the scripts.
