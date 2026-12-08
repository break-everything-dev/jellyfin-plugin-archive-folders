# Report: Archive Folders for Jellyfin 12.4

Date: 2026-12-08. Plugin 0.1.0.0, Jellyfin 12.4.0 (built from source, tag `v12.4`), .NET 10,
FUSE 3.14 (Debian `fuse3`). Official result: **acceptance run 15** (`scripts/acceptance/run.sh`,
both modes in one run, nothing else running). Its files are in
[acceptance-run15/](acceptance-run15/): summary, results.json, T3 timings per mode, T15 table, full
log. Runs 11 to 14 are kept beside it.

## Results per mode

| Mode | Spec tests T1-T20 | Extra checks the owner asked for | Total rows |
|---|---|---|---|
| **Basic** | **19 pass, 1 fail (T13), 0 not run** | 6 pass (T4-untouched, R5.7-listener, R5.4-artwork, R5.7-listener-lifecycle, T2-writable, T3-writable) | 25 pass, 1 fail |
| **Full** (FUSE) | **17 pass, 3 fail (T6, T13, T20), 0 not run** | 7 pass (T4-untouched, T2-read-only, T3-read-only, R5.7-listener, R5.4-artwork, view-down, R7.3-views-lifecycle) | 24 pass, 3 fail |

The suite's own summary lines read "Basic mode: 25 pass, 1 fail, 0 not run" and "Full mode: 24
pass, 3 fail, 0 not run", because they count the extra rows. T4 ran in both configurations in
each mode (media read-only for the server, and fully writable). After the run, `treeguard verify`
on all three fixture trees is OK (23 / 544 / 27 entries).

## What fails or is unproven (read this first)

1. **T13 fails in both modes, on memory only.** Peak server memory against a plain control of
   the same shape (63 libraries each); the limit is the control plus 256 MB:

   | Run | Basic: plugin / control / excess | Full: plugin / control / excess |
   |---|---|---|
   | 11 | 1030 / 673 / +357 MB | 1126 / 683 / +443 MB |
   | 12 | (crashed in packaging) | 1073 / 707 / +366 MB |
   | 13 | 1195 / 692 / +503 MB | 1085 / 698 / +387 MB |
   | 14 | 1180 / 705 / +475 MB | 1081 / 692 / +389 MB |
   | **15** | **1381 / 697 / +684 MB** | **1135 / 658 / +477 MB** |

   The other T13 criteria pass in both modes:
   - plugin-owned files on disk: 0 MB (cap 50);
   - data/cache/temp growth: 41.4 MB (Basic) and 40.3 MB (Full), against 53.5 / 53.4 MB on the control;
   - extracted media copies: none.

   Run 15's Basic excess is the highest so far. I have not found why. One possible cause: screen
   grabs that the bug fixed today (item 7 below) used to switch off, but T13 runs on its own
   server, so that is not shown. Full mode is the more telling number: the plugin decodes, but
   the images and trickplay are Jellyfin's own code reading files from the view.

   The two measures the owner asked for are in and were measured one at a time (DECISIONS
   2026-12-07):
   - image work one item at a time: +433 → +406 MB;
   - `malloc_trim` after bursts: → +365 MB.

   Each gain was inside the run-to-run noise of the control (~70 MB). `MALLOC_ARENA_MAX=2`
   (optional tip only) did not lower the peak (1265 vs 1195 MB), but about 230 MB less was held
   after the scan. Trickplay stays on by default. **Not solved; the test is not loosened.**
2. **Full mode, plugin folder deleted by hand: T6 (second half) and T20 fail** (blocker B7 in
   [BLOCKERS.md](BLOCKERS.md)).
   - Without the plugin there are no views. The server's next scan removes every archive item
     cleanly: rows 0, orphans 0, no log errors, plain content plays.
   - What remains is 33 empty two-character "bucket" folders (`data/trickplay/<xx>`,
     `data/metadata/library/<xx>`) above the deleted items' folders.
   - Jellyfin 12.4 does the same with no plugin installed. I measured it: two film folders
     removed by hand from a plain library, one scan, 5 empty bucket folders left.
   - When the folder is deleted by hand, no plugin code runs, so the plugin cannot prevent it.
     Uninstall through the Dashboard leaves nothing (first half of T6 passes).
3. **The scan-time cost is real but under the limit (T11 passes: Basic +4.6%, Full +7.4%).**
   - Samples are now the server's own record of each scan (Scan Media Library start to end).
     Until run 14 they were wall-clock time to "idle" as the harness saw it.
   - The harness polled in ~1 s steps until three quiet polls. That tail (2-4 s) moved samples
     between ~14.2 and ~16.2 s. This is why T11 failed in runs 7/9/10 and in Full run 14
     (+14.6%).
   - The owner's method is unchanged: warm-up discarded, five alternating pairs, medians, 10%.
   - **I changed what is timed after a failure.** The reason is in DECISIONS (2026-12-08): the
     harness quantisation was my own bug, shown in the server logs. Both kinds of sample are
     reported side by side.
   - Run 15, server time:
     - Basic: without [12.48, 12.59, 12.55, 12.14, 12.34], with [13.19, 12.83, 13.06, 13.22, 12.8].
     - Full: without [12.31, 12.62, 12.36, 12.43, 12.27], with [13.39, 13.27, 13.14, 12.88, 13.28].
   - In this run the wall-clock samples are all 16.2-16.3 s in both arms, which would also pass.
   - The plugin costs a real 0.6-0.9 s per scan of 120 films that contain no archives. Full
     mode's 7.4% is the closest any passing test comes to its limit.
4. **The server logs the loopback token (Basic mode).**
   - The plugin's own log lines never contain it (tested: 0 lines).
   - Jellyfin logs item paths and ffmpeg command lines, which contain it: 402 lines in the main
     server's log in run 15.
   - The owner's answer (R5.7) is in place: on Linux the listener accepts only Jellyfin and its
     ffmpeg/ffprobe children, with the token as the second factor. A request with the right
     token from another process is refused (403) and logged.
   - The user guide says the server's logs are private. Full mode has no listener and no token.
5. **Large compressed files are slow in some formats.** Library benchmark, one 387 MB video,
   after Stage 4 ([BENCHMARKS.md](BENCHMARKS.md)):
   - **tar.bz2:** 25.5 s to first byte (was 53.8 s). Listing a tar means decoding all of it, and
     bzip2 decodes video at about 15 MB/s.
   - **7z LZMA2:** seeking back to 25% takes 4.0 s. Seeks restart at the last dictionary reset,
     every 128 MB in multi-threaded 7-Zip files. One-thread 7z files and compressed RAR restart
     from the start, so time grows with the file (tens of seconds near the end of a 4 GB film).
   - **tar.xz:** made with one thread, still 6.5-10 s to first byte. Multi-block files (`xz -T`,
     pixz) now take 0.2 s.

   The owner accepted these for now as the price of having no disk cache (R5.4). The user guide
   gives the numbers. T3 passes because the fixture files are small.
6. **Formats and methods not supported** (T15, archives from other tools; T15 passes in both
   modes):
   - 50 files are in formats the plugin does not claim, and are left alone.
   - 42 archives are "partly unsupported": readable entries equal the reference tool's; the rest
     are skipped with a warning. Unsupported:
     - 7z filters BCJ/BCJ2/ARM/PPC/SPARC/Delta, and PPMd and bzip2 inside 7z;
     - zip methods 12, 14 and 98.
   - 28 encrypted archives and 2 others are skipped.
7. **A plugin bug found and fixed today, too late for any run but 15.**
   - Basic T17 had failed in runs 13 and 14 at "all on again restores T2": screen grabs were
     missing on two items.
   - Cause: the T15 libraries hold a non-video entry (`7Zip.solid.Deflate/3.bin`). ffmpeg
     failed on it, and the plugin's feature guard took that as "this feature is broken for this
     Jellyfin version". Screen grabs were switched off for the whole server until a restart.
   - A user with one damaged file in an archive would have hit the same thing.
   - Now a file ffmpeg cannot read gets no image and a warning, like a plain file. This applies
     to screen grabs, embedded images, cover art and trickplay. Interface breakage still
     switches the feature off.
   - Shown by a T15+T17 trial and by run 15 (T17 PASS).
8. **Open question for the owner (SPEC_QUESTIONS 7).** In place, a Full-mode view hides the real
   library folder from every other user while Jellyfin runs: a downloader writing into it sees
   the read-only view. On read-only media the plugin falls back to a separate path, which is a
   one-time manual step that has to be undone on uninstall. I kept "in place by default" (R7.3),
   with the caveat shown on the settings page and in the guide.
9. **Accepted Basic-mode differences** (spec 1a):
   - no Download;
   - other devices stream through the server;
   - archive items stay listed if the plugin folder is deleted by hand (22 entries in T6/T20;
     reinstall + uninstall removes them, tested).
10. **Interpretations** (accepted by the owner; DECISIONS.md): T17's "nothing changes beyond the
    failed feature's own effect"; T15's "log errors count only if the extracted file does not
    cause them too"; T6's settle scans before the "before install" snapshot.

## Full mode: what was measured (Stage 2)

- **Mode choice (T16):**
  - FUSE available: starts in Full (94 views up before the first scan).
  - FUSE made unavailable after the first start: stays Full, shows an error and mounts nothing
    (sticky), until FUSE is back or Basic is forced.
  - The settings page warns before any mode change.
  - Without FUSE: starts in Basic and stays there when FUSE appears later.
- **Views lifecycle (R7.3-views-lifecycle):**
  - views removed on disable without a restart, and on uninstall;
  - after `kill -9` of the server, 12 views before → 0 after (a watchdog child unmounts them) → 12
    after the restart, mounted before start-up completed.
- **View down (view-down):**
  - FUSE removed under a running server: the scan removes nothing (listing fails).
  - No views at all: the plugin cancels the library scan.
  - Views back: same item ids, dates added, played state, resume position, favourites and playlist.
- **Read-only media:** in-place mounts are refused. T2/T3 also pass in the read-only
  configuration, where the harness makes the one-time step.
- **Archives untouched:** T4-untouched strict, ctime included, in Full mode as well.

## Timing: T3 through the server (run 15)

Measured through Jellyfin (`/Videos|Audio/{id}/stream` with a Range header), slowest item per
class. All 34 variants meet the targets in both modes, in both configurations, and in T8's rerun.

| Class | Variants | Basic: start / fwd / back max | Full: start / fwd / back max |
|---|---|---|---|
| stored | 10 | 0.031 / 0.016 / 0.017 s | 0.031 / 0.019 / 0.020 s |
| compressed | 15 | 0.877 (tar-xz-mt) / 0.359 / 0.381 s | 0.853 (tar-xz-mt) / 0.366 / 0.025 s |
| nested-stored | 2 | 0.071 / 0.038 / 0.013 s | 0.072 / 0.036 / 0.013 s |
| nested-compressed | 7 | 0.363 / 0.378 / 0.334 s | 0.331 / 0.380 / 0.029 s |

Full mode's fast "seek back" is most likely the kernel's page cache for the view (bytes read
earlier in the same test). I did not verify this. Per-variant tables:
`python3 scripts/acceptance/timing_table.py docs/acceptance-run15/{Basic,Full}-T3_timings.json`.

T12: a 4.3 GiB stored tar entry reads at start / past 4 GiB / end in 0.106 / 0.017 / 0.014 s
(Basic) and 0.085 / 0.018 / 0.014 s (Full); 500 small archives give 500 items and no log errors.

## Timing: archive library with one large file (after Stage 4)

From [BENCHMARKS.md](BENCHMARKS.md): one 387 MB video in each format, cold process, three runs,
medians. All reads byte-equal. The plugin's decoder is the same in both modes.

| Archive | First byte | Jump to 50% | Back to 25% | Back to 10% | Peak memory | T3 target |
|---|---|---|---|---|---|---|
| zip / rar / nested zip, stored | 79-86 ms | <1 ms | <1 ms | <1 ms | 0 MB | met |
| zip deflate | 108 ms | 362 ms | 0.6 ms | 1.5 ms | 5.7 MB | met |
| tar.gz (nested in zip) | 747 (739) ms | 0.9 ms | 0.8 ms | 1.5 ms | 6.3 MB | met |
| tar.zst | 769 ms | 158 ms | 98 ms | 47 ms | 130 MB | met |
| rar compressed | 190 ms | 3.0 s | 1.6 s | 641 ms | 108 MB | met |
| tar.xz, 16 blocks | 200 ms (was 6.5 s) | 94 ms | 147 ms | 79 ms | 36 MB | met |
| 7z LZMA2, resets every 128 MB | 96 ms | 2.6 s (was 8.3 s) | **4.0 s** | 1.3 s | 102 MB | **missed** |
| tar.bz2 | **25.5 s** (was 53.8 s) | 122 ms | 123 ms | 62 ms | 16 MB | **missed** |

Stage 4 changes, each measured before and after (DECISIONS 2026-12-07):
- a faster bzip2 decoder (now faster than `bzip2 -dc` on the same file);
- xz block seek points;
- 7z LZMA2 dictionary-reset seek points.

New fixture variants `tar-xz-mt` and `7z-lzma2-mt` test the last two end to end.

## Memory and disk (T13, run 15)

| | Basic: control | Basic: archives | Full: control | Full: archives |
|---|---|---|---|---|
| Peak server memory | 697 MB | **1381 MB** (limit 953: **fail**) | 658 MB | **1135 MB** (limit 914: **fail**) |
| Memory at the end (RSS) | 600 MB | 908 MB | 608 MB | 1079 MB |
| Growth of data/cache/temp | 53.5 MB | 41.4 MB (pass) | 53.4 MB | 40.3 MB (pass) |
| Plugin-owned bookkeeping on disk | 0 | 0 MB (pass) | 0 | 0 MB (pass) |
| Extracted media copies | none | none | none | none |
| Artwork copied from archives | 0 | 762,606 bytes | 0 | 0 (the server reads it in the view) |

The plugin's decoder memory peaked at its 256 MB cap in both modes. The plugin counts artwork
copies separately from the 50 MB bookkeeping cap, as the owner asked; the settings page shows the
same figure.

## Owner conditions: status

- **Loopback listener (Basic; R5.7-listener and R5.7-listener-lifecycle pass):**
  - Bound to 127.0.0.1 only; not reachable on 172.17.0.2 or ::1.
  - Linux peer check: other processes refused (403) even with the right token.
  - Token checks: missing, wrong or wrong-length tokens get 404; other methods 405; range GET
    206; HEAD 200.
  - Archives outside the library folders get 404. No plugin log line contains the token.
  - A taken port at start-up is reported (log and settings page) and the port is not switched;
    freeing the port recovers.
  - The listener stops on disable and on uninstall.
- **NFO:** leftover temp folders are removed at start-up and on uninstall.
- **Artwork:** shown in the table above. The 10 MB per-image limit is tested with an 11 MB poster.
- **T13 measures:** done and measured (item 1).
- **Slow formats in the user guide with numbers:** done ("Speed of the formats").
- **Peer check, new T11 method, same-shape T13 control:** in the suite and in this run.

## Deviations and assumptions

- **Licensing:** compressed RAR, LZMA/LZMA2, xz and zstd use the SharpCompress that ships with
  Jellyfin, never bundled ([DEPENDENCIES.md](DEPENDENCIES.md)). If it is missing, the format is
  skipped with a warning (T8, both modes).
- **Packaging:** the suite's repeated re-packaging skips the NuGet vulnerability audit
  (`NUGET_AUDIT=false`). This is because api.nuget.org outages crashed run 12. T1's build and
  `scripts/package.sh` still run the audit. JPRM warns that the manifest has no image; that is
  cosmetic.
- **My mistakes this session** (each in DECISIONS):
  - I started a build while a T11 trial was running, breaking the one-heavy-job rule. That trial
    was discarded.
  - The harness bias in T11 (item 3) was my own change.
  - Suite-only fixes: waiting for the server's item refreshes before comparing (T17), and
    keeping each test server's log.
- **Full mode needs FUSE in the container:** `--device /dev/fuse --cap-add SYS_ADMIN`, and on
  AppArmor hosts `--security-opt apparmor:unconfined`. This VM has it. The plugin never runs
  anything as root.

## Check by hand at http://localhost:8096

- **Server:** the suite's main test server, left running in **Full mode**. The mode is chosen
  per server, so one server cannot show a Basic-mode and a Full-mode library set at once. It is
  Jellyfin 12.4 with the 12.4 web client, data in `/var/tmp/acc/main`.
  - If the container restarted: `scripts/acceptance/server.sh start /var/tmp/acc/main`.
  - To see Basic mode, force it on the settings page and restart. The page warns first; archive
    items are re-created.
- **Login:** user `admin`. The password is random: `cat /var/tmp/jf-admin-password` inside the
  container.
- **Plugin:** Archive Folders 0.1.0.0, Active, mode Full, no listener, 114 views mounted
  (`grep -c fuse.archivefolders /proc/self/mountinfo`).
- **Libraries (114, 823 media items):**
  - `Movies plain` / `Shows plain` / `Music plain` are real folders.
  - Each of the 34 archive variants (zip, rar, 7z, tar.*, split sets, nested...) has the same
    libraries made from archives. The single-file variants have Movies only.
  - Also present: the suite's T9/T12/T15/T19 libraries and `Edge`.
  - In Full mode an archive appears as a folder: try Download, or play on any client.
- **Settings:** Dashboard > Plugins > Archive Folders shows the mode and why, the formats, the
  features and the artwork bytes.

## Where things are

- [STATUS.md](STATUS.md) (resume point), [DECISIONS.md](DECISIONS.md),
  [SPEC_QUESTIONS.md](SPEC_QUESTIONS.md) (7 is open), [BLOCKERS.md](BLOCKERS.md) (B7),
  [USER_GUIDE.md](USER_GUIDE.md), [BENCHMARKS.md](BENCHMARKS.md),
  [T15_RESULTS.md](T15_RESULTS.md), [adr/](adr/).
- Plugin zip and manifest: `dist/archive-folders_0.1.0.0.zip` (sha256 `9d4869aa…f377f78f`) and
  `dist/manifest.json` (git-ignored; `scripts/package.sh 0.1.0.0`).
- Fixtures `/tmp/jf-fixtures`, T15 archives `/tmp/t15/sharpcompress`, bench data `/var/tmp/bench`,
  test servers `/var/tmp/acc`. All are outside the repository and can be rebuilt with the scripts.
