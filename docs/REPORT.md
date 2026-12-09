# Report: Archive Folders for Jellyfin 12.4

Date: 2026-12-09. Plugin 0.1.0.0, Jellyfin 12.4.0 (built from source, tag `v12.4`), .NET 10,
FUSE 3.14 (Debian `fuse3`). Licence: GPL-3.0-only (`LICENSE`, plugin description, package,
assemblies).

The official result is **acceptance run 17**: `scripts/acceptance/run.sh`, both modes in one run,
nothing else running, 01:20 to 05:03. Its files are in [acceptance-run17/](acceptance-run17/):
summary, results.json, T3 timings per mode, T15 table and the full log.

Run 16, also complete, is kept as a record in [acceptance-run16/](acceptance-run16/) and is
superseded. My own leftover test data spoiled one T13 criterion, and two harness gaps hit Full
mode; its README explains. No plugin code changed between run 16 and run 17.

This report covers kickoff 4: Full mode with **separate views**, turned on by the owner per
library. Every library is in Basic mode out of the box.

## Results per mode

| Mode | Spec tests | Extra checks the owner asked for | Total rows |
|---|---|---|---|
| **Basic** | **T1-T20: 19 pass, 1 fail (T13), 0 not run** | 7 pass (T4-untouched, R5.7-listener, R5.4-artwork, T6-control, R5.7-listener-lifecycle, T2-writable, T3-writable) | 26 pass, 1 fail |
| **Full** (FUSE) | **T1-T21: 18 pass, 3 fail (T6, T13, T20), 0 not run** | 7 pass (T4-untouched, R5.7-listener, R5.4-artwork, view-down, R7.3-views-lifecycle, T2-writable, T3-writable) | 25 pass, 3 fail |

- The suite's own lines read "Basic mode: 26 pass, 1 fail, 0 not run" and "Full mode: 25 pass,
  3 fail, 0 not run".
- T21 (separate views) is a Full-mode test.
- **Archives were never modified.** T4-untouched ran first in each mode, strict, ctime included,
  and passed. T4 passed at the end of each mode. `treeguard verify` after the run gave OK on all
  three fixture trees (23 / 544 / 27 entries).

## What fails or is unproven (read this first)

1. **T13 fails in both modes, on memory only.** The limit is the peak memory of a plain control
   of the same shape (63 libraries each) plus 256 MB.

   | Run | Basic: plugin / control / excess | Full: plugin / control / excess |
   |---|---|---|
   | 15 | 1381 / 697 / +684 MB | 1135 / 658 / +477 MB |
   | 16 | 1459 / 704 / +755 MB | 1397 / 699 / +698 MB |
   | **17** | **1157 / 670 / +487 MB** | **1384 / 699 / +685 MB** |

   The other criteria pass in both modes:
   - plugin-owned files on disk: 0 MB;
   - data/cache/temp growth: 42.2 MB (Basic) and 40.8 MB (Full), against 53.6 / 53.8 MB on the
     control;
   - extracted media copies: none.

   In Full mode the plugin's decoder sat at its 256 MB cap (`plugin decoder memory peak 256`,
   now 253). Most of Full's excess is that cap plus the server's own work reading through the
   views. Run-to-run spread is large (Basic +487 to +755 MB). **Not solved; the test is not
   loosened.** The Stage 3 measurement (section "Memory vs library size") shows the part that
   grows with library size is small, as long as the archives are stored. The excess comes from
   decoding compressed archives, up to the cap.
2. **Full mode, plugin folder deleted by hand: T6 (second half) and T20 fail** (SPEC_QUESTIONS 8,
   blocker B7).
   - In Full mode the plugin points each library at its view path. When the folder is deleted
     by hand, no plugin code runs. The libraries keep pointing at the view paths, where the
     plugin's links to the real folders stand.
   - Ordinary content therefore stays listed and playable (T21 checks this). But the plain films
     now carry ids made from the view path. The server dropped the trickplay folders of their
     old ids: 15 paths (5 films × 3) listed as REMOVED. Nothing was added.
   - The next scan removes every archive item cleanly: rows 0, orphans 0, no log errors.
   - To undo it, point the libraries back at the real folders, or reinstall and uninstall. The
     user guide says so.
   - **Uninstall from the Dashboard leaves nothing** (first half of T6 passes). Run 17 had to fix
     one case first: the switch back re-made three library posters after the clean-up had run.
     The order is now fixed (DECISIONS 2026-12-08).
3. **Throughput through a view is lower than direct** (Stage 3, measured; no test limit applies):
   - 8 GB file, sequential: 214-219 MB/s through a view, 753-817 MB/s direct, about 3.5×
     slower. Every 128 KiB request goes through user space.
   - Random 64 KiB reads: about the same (0.9-1.3 ms against 0.8-1.1 ms).
   - Jellyfin static stream of a 1 GB film: cold 290 MB/s, warm 518-556 MB/s, against
     1047-1196 MB/s from a plain library. Time to the first byte: 76 ms cold, 13-16 ms warm,
     against 14-16 ms.
   - Playback is far below these rates. Large downloads out of a Full library are the case that
     feels it.
4. **Switching a library to Full mode costs about one scan, once.**
   - 94 libraries took 217-231 s.
   - The two T15 libraries of third-party archives took 919 s. They are large compressed
     archives that are read through again.
   - A 1600-film library took 161 s.
   - While a switch runs, library scans are cancelled and the settings page shows the switch.
5. **Server threads grow with the number of views.** There is one helper process for any number
   of views (the crash guard). But each view's FUSE loop adds threads inside the server process:
   30 / 65 / 204 threads for 1 / 10 / 40 views. libfuse starts at most 10 workers per view, on
   demand. I did not tune this.
6. **Deleting an archive item through the server returns HTTP 500** (T21). The view refuses the
   change (EROFS/EACCES), the archive is unchanged (sha256 equal), and the server logs the
   failure as an error. I did not compare this with deleting a plain read-only file.
7. **Things learnt the hard way, now fixed** (all in DECISIONS 2026-12-08):
   - **Views switched on had no watcher until a restart.** A downloader's changes in the real
     folder reached the library only at the next scan. T21 found it; it is fixed and passes.
   - **Trickplay work queued for an item that is gone** (a library switched meanwhile) now
     skips it.
   - **My mistakes:**
     - I left Stage 2/3 test data in /var/tmp, which tripped T13's media-copies check in
       run 16.
     - T21's scratch copy did the same. T21 now removes it.
     - Two harness gaps: paths below a view were not mapped to their real folder in
       T4-untouched and T15. Fixed in the suite without changing what the tests require.
8. **Carried over unchanged from earlier reports** (details in the previous REPORT in git,
   commit 0e01ec9, and [BENCHMARKS.md](BENCHMARKS.md)):
   - **Large compressed files are slow in some formats:**
     - tar.bz2: 25.5 s to the first byte.
     - 7z LZMA2: 4.0 s to seek back.
     - one-thread tar.xz: 6.5-10 s.
     - no disk cache (R5.4). T3 passes because the fixture files are small.
   - **Basic mode: the server logs the loopback token** in item paths and ffmpeg command lines.
     On Linux the listener serves only Jellyfin and its ffmpeg children (R5.7). Full mode has no
     listener and no token.
   - **Formats not supported** (T15): 50 files in formats the plugin does not claim, 42 archives
     partly unsupported (7z BCJ/BCJ2/ARM/PPC/SPARC/Delta filters, PPMd and bzip2 inside 7z, zip
     methods 12/14/98), 28 encrypted and 2 others skipped.
   - **Accepted Basic-mode differences** (spec 1a):
     - no Download;
     - other devices stream through the server;
     - 22 archive entries stay if the plugin folder is deleted by hand. Reinstall + uninstall
       removes them; tested.
9. **Interpretations** (accepted by the owner, DECISIONS.md):
   - **T6/T20 ignore the server's own empty bucket folders.** The T6-control row measures them on
     a plain library without the plugin: 12 folders of 2 kinds. 60 were ignored in Full T6/T20,
     0 in Basic.
   - **T11 times the server's own scan record** and reports wall-clock samples beside it.
   - Earlier interpretations of T17, T15 and T6 are unchanged.

## Full mode with separate views (kickoff 4)

- **Out of the box (T1, T16):**
  - Every library is in Basic mode and no setting is changed.
  - With FUSE present, the settings page offers Full mode and the log says so once.
  - Without FUSE, the page says why Full mode is not offered.
- **Turning it on (T16):**
  - The owner picks libraries (or all) and confirms.
  - 94/94 libraries switched, with 94 views up. In place stayed off (the default).
  - Forcing Basic switched them all back, and Full mode was refused while forced.
  - It is sticky across a restart.
  - With FUSE made unavailable, the libraries stay Full with a logged error, no mounts, and
    links at the view paths. With FUSE back, the 94 views came back.
- **Identity across the switch (smoke tests, docs/bench/2026-12-08-switch-smoke.json):**
  - Tested both ways, for plain and archive items: played state, resume position, favourites
    and playlist entries are carried over. Watch state is also kept through T21's restart, upgrade and
    disable/enable checks.
  - **Carried in the code but not tested:** play count, ratings, likes, chosen audio/subtitle
    streams and collection entries.
  - Item ids are new at the view, because they come from the path.
- **Separate views (T21, all sub-checks):**
  - The real folder is not locked. Another user's cp/mv/rm in it succeed, show in the view at
    once, and reach the library without a scan (real-time monitor on).
  - Ids, metadata, images and watch state are the same after a restart, a container restart
    (kill -9 + FUSE gone) and an upgrade.
  - The view root on disk holds only empty folders.
  - Deleting an ordinary item and saving NFO/artwork next to media behave exactly as in a plain
    control library.
  - Archive changes through the view are refused, and the zips are unchanged.
  - Off/on gives the same view path.
  - With the view down in each of four ways, ordinary films stay listed (same ids) and playable:
    server stopped, crash, disable, plugin deleted by hand.
- **Lifecycle (R7.3-views-lifecycle, T5, T10):**
  - Disable points libraries back at their real folders within the 30 s check, without a
    restart. Enable puts them back on the same views.
  - Uninstall points them back and removes the views folder.
  - After kill -9: 12 views → 0 within 2 s, links back → 12 after the restart, mounted before
    start-up completed.
  - The plain library dump is identical before install, after install and after uninstall (T5).
- **View down (view-down):**
  - FUSE removed under a running server: one scan removes nothing.
  - No views: the plugin cancels the scan.
  - Views back: same ids, dates added, played state, resume position, favourite and playlist.
- **Scan cost (T11):** -0.2% with the plugin (12.23 against 12.25 s; Basic +2.9%).

## Stage 3 measurements

Full tables: [bench/2026-12-08-full-measure.md](bench/2026-12-08-full-measure.md).

**Memory vs library size** (peak server memory, stored zip films):

| Films | No plugin | Basic | Full (incl. the switch) |
|---|---|---|---|
| 100 | 390 MB | 369 MB | 391 MB |
| 400 | 391 MB | 386 MB | 426 MB |
| 1600 | 409 MB | 432 MB | 463 MB |

What it depends on:
- mostly the server itself;
- Basic: about 15 MB per 1000 films;
- Full: the one-time switch, about 55 MB at 1600 films;
- compressed formats: decoder memory up to the cap (default 256 MB), which is what T13 sees.

**Helper processes:** one (the crash guard) for 1, 10 or 40 views; no fusermount3 stays running.
- Guard killed: a new one 10.3 s later, logged.
- Server killed after that: 0 of 40 mounts left and 40 links back in 2.0 s.

**Throughput:** item 3 above.

**Views take no disk space:** the view root is one empty folder per view, about 4 KiB each
(T21: `d 4096` entries only; switch smoke: 3 folders, 8 KiB).

## Timing: T3 through the server (run 17)

Slowest item per class, through Jellyfin (`/Videos|Audio/{id}/stream` with a Range header). All 34
variants meet the targets in both modes, in both configurations, and in T8's rerun.

| Class | Variants | Basic: start / fwd / back max | Full: start / fwd / back max |
|---|---|---|---|
| stored | 10 | 0.044 (rar-store) / 0.018 / 0.018 s | 0.038 (zip-split) / 0.019 / 0.016 s |
| compressed | 15 | 0.803 (tar-xz-mt) / 0.360 / 0.378 s | 0.836 (tar-xz-mt) / 0.353 / 0.019 s |
| nested-stored | 2 | 0.070 / 0.038 / 0.017 s | 0.072 / 0.040 / 0.013 s |
| nested-compressed | 7 | 0.357 / 0.386 / 0.348 s | 0.327 / 0.353 / 0.028 s |

T12: a 4.3 GiB stored tar entry reads at start / past 4 GiB / end in 0.101 / 0.018 / 0.013 s
(Basic) and 0.079 / 0.017 / 0.013 s (Full). 500 small archives give 500 items and no log errors.
Per-variant tables: `python3 scripts/acceptance/timing_table.py docs/acceptance-run17/{Basic,Full}-T3_timings.json`.

## Owner conditions: status (kickoff 4)

| Condition | Status |
|---|---|
| Separate views the default; in place an advanced opt-in, off | Done. T16 and T21 check off-by-default. The page warns. |
| Plugin repoints libraries via the public API on Full on, and back on off, uninstall and disable | Done. T16, T21, R7.3-views-lifecycle. Enable resumes Full on the same views. |
| Basic out of the box, no setting changed; Full offered with FUSE, turned on by the owner for all or chosen libraries | Done. T1, T16, settings page, user guide. |
| View paths never move | Done. Same path after restart, container restart, upgrade and off/on (T21). There is no relocation feature. |
| Views take no disk space (prove it) | Shown. Empty folders only (T21, Stage 3). |
| T6/T20 ignore the server's empty bucket folders, measured on a plain library | Done. T6-control row. |
| T11 server-record timing, both sample kinds reported | Done. |
| T13 stays a reported failure | Reported, item 1. |
| GPLv3, one licence | `LICENSE` is GPLv3. The plugin description, package and both assemblies say GPL-3.0-only. |
| Decoder provenance | [DEPENDENCIES.md](DEPENDENCIES.md) |
| Archives-never-modified first in every run | T4-untouched is first in each mode. |

## Deviations and assumptions

- **Packaging:**
  - The suite's repeated re-packaging skips the NuGet audit (`NUGET_AUDIT=false`).
  - T1's build and the final `scripts/package.sh` still run it.
  - JPRM's "no image" warning is cosmetic.
- **SharpCompress:** compressed RAR, LZMA/LZMA2, xz and zstd come from the SharpCompress that
  ships with Jellyfin and are never bundled. If it is missing, the format is skipped with a
  warning (T8).
- **The status line wording** says "...; Basic mode for the others" even when no library is
  Basic. Cosmetic; not changed after the run.
- **Docker:** Full mode needs `--device /dev/fuse --cap-add SYS_ADMIN` (plus
  `--security-opt apparmor:unconfined` on AppArmor hosts). The plugin never runs anything as
  root.

## Check by hand at http://localhost:8096

- **Server:** the suite's main test server, left running in **Full mode with separate views**:
  94 of 94 libraries, 94 views mounted, in place 0, no loopback listener.
  - Jellyfin 12.4, data in `/var/tmp/acc/main`.
  - If the container restarted: `scripts/acceptance/server.sh start /var/tmp/acc/main`. The
    views come back before the first scan.
- **Login:** user `admin`. The password is random: `cat /var/tmp/jf-admin-password` inside the
  container.
- **Plugin:** Archive Folders 0.1.0.0, Active. Dashboard > Plugins > Archive Folders shows each
  library's mode, the Full mode switch (with the in-place option under Advanced), formats and
  features.
- **Where the views are:**
  - On disk: `/var/tmp/acc/main/data/data/archive-folders/views/<code>/<folder>`.
  - Each library's settings show its view path. `grep -c fuse.archivefolders /proc/self/mountinfo`
    gives 94.
- **Libraries:**
  - `Movies plain` / `Shows plain` / `Music plain` and one set per archive variant (zip, rar, 7z,
    tar.*, split sets, nested...).
  - An archive appears as a folder. Try Download, or play on any client.
  - Try Basic mode: turn Full mode off for one library on the settings page.

## Where things are

- [STATUS.md](STATUS.md) (resume point), [DECISIONS.md](DECISIONS.md),
  [SPEC_QUESTIONS.md](SPEC_QUESTIONS.md), [BLOCKERS.md](BLOCKERS.md),
  [USER_GUIDE.md](USER_GUIDE.md), [adr/0004](adr/), [DEPENDENCIES.md](DEPENDENCIES.md),
  [BENCHMARKS.md](BENCHMARKS.md), [bench/](bench/).
- Plugin zip and manifest:
  - `dist/archive-folders_0.1.0.0.zip` (sha256
    `2df5358dfb9a44c262eb92515d5fd584641c293381e6a1cd45b125d33cb9277d`: plugin, core library,
    LICENSE, meta.json) and `dist/manifest.json`.
  - Git-ignored; rebuild with `scripts/package.sh 0.1.0.0`.
- Fixtures `/tmp/jf-fixtures`, T15 archives `/tmp/t15/sharpcompress`, test servers `/var/tmp/acc`.
  All are outside the repository and can be rebuilt with the scripts.
