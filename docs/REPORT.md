# Report: Archive Folders for Jellyfin 12.4

Date: 2026-12-07. Plugin 0.1.0.0, Jellyfin 12.4.0 (built from source, tag `v12.4`), .NET 10.
Official result: **acceptance run 10** (`scripts/acceptance/run.sh`, one build, nothing else
running). Its files are kept in [acceptance-run10/](acceptance-run10/): summary, results.json,
timings, T15 table, full log.

## Results per mode

| Mode | Spec tests T1-T20 | Extra checks the owner asked for | Total rows |
|---|---|---|---|
| **Basic** | **18 pass, 2 fail (T11, T13), 0 not run** | 4 pass (T4-untouched, R5.7-listener, R5.7-listener-lifecycle, R5.4-artwork) | 22 pass, 2 fail |
| **Full** (FUSE) | **0 pass, 0 fail, 20 not run** | - | 20 not run |

The suite's own summary line reads "Basic mode: 22 pass, 2 fail, 0 not run", because it counts the
four extra rows. T4 ran in both configurations (media read-only for the server, and fully
writable), and T2/T3 were repeated in the writable one (both pass).

## What fails or is unproven (read this first)

1. **Full mode has never run.** There is no FUSE in this sandbox (`/dev/fuse` missing, no
   `fusermount3`). All 20 Full-mode tests are **NOT RUN**. The Full-mode code (libfuse3 mount
   layer and the portable `ArchiveView` under it) is written. `ArchiveView` is unit-tested without
   a mount against every variant. The mount itself has never been made. To run them: start the
   container with `--device /dev/fuse --cap-add SYS_ADMIN` (or equivalent), install `fuse3`, then
   run `scripts/acceptance/run.sh`. The suite detects FUSE and runs T1-T20 in Full mode as well.
2. **T13 fails on memory.** Peak server memory over the compressed and nested variants was
   **1414 MB, against 498 MB for the same run on `plain/`**. The limit is the plain peak plus the
   256 MB cap, about 754 MB. The other T13 criteria pass:
   - plugin-owned files on disk: 0 MB (cap 50 MB);
   - data/cache/temp growth: 40.3 MB against 6.6 MB on plain/, i.e. 33.7 MB more, within +50 MB;
   - extracted media copies: none found.

   Diagnosis (details in [DECISIONS.md](DECISIONS.md), 2026-12-07):
   - About 300 MB of the gap is shape, not the plugin. The suite's plain run has 3 libraries, the
     archive run 66; a plain control with the same 66 libraries peaks at 538-573 MB.
   - The rest is two things:
     - Managed garbage from decoder buffers. This is now bounded: the budget counts
       released-but-uncollected bytes and forces a collection.
     - Native memory the glibc allocator keeps after use, about 700 MB free inside 58 per-thread
       arenas. Almost all large native allocations came from the server's own image code
       (SkiaSharp: trickplay tiles and screen grabs for archive items): 4.2 GB churned against
       0.9 GB on plain/. Trickplay off saves about 220 MB; all mirrored features off still peak
       at about 950 MB.
   - **Not solved.** Options I have not taken, because each needs the owner:
     - the server operator setting `MALLOC_ARENA_MAX` (outside a plugin's reach);
     - turning trickplay off for archive items by default (a visible difference from folders).
3. **T11 fails at +14.1%, and I believe the method, not the plugin, causes it.** The samples
   (seconds) are below. In each full run the very first scan, without the plugin, is 2 s faster;
   every other sample is 16.16-16.19 s with or without the plugin, and so are all eight in two
   solo T11 runs (+0.0%, -0.1%). Best-of-2 picks that one outlier. I did not change the test
   after it failed; the method is a question for the owner (SPEC_QUESTIONS 6).

   | Run | without | with |
   |---|---|---|
   | 7 | 14.14, 16.18 | 16.16, 16.16 |
   | 9 | 14.15, 16.18 | 16.17, 16.16 |
   | 10 | 14.16, 16.17 | 16.17, 16.16 |
4. **The server logs the loopback token.** The plugin never logs it (all plugin log lines are
   redacted; tested in R5.7-listener). But Jellyfin itself logs item paths and ffmpeg command
   lines, and in Basic mode those contain the token. In run 10 that was 376 of the main server's
log lines (SPEC_QUESTIONS 5). The listener accepts
   loopback connections only, so a leaked token is useless from another machine. Treat the
   server's logs as private.
5. **Large compressed files in three formats miss the timing targets** (library benchmark below,
   one 387 MB video):
   - tar.bz2: listing takes 54 s, because my bzip2 decoder runs at ~7 MB/s.
   - tar.xz: first byte 6.5 s.
   - 7z LZMA2: seeking back to 25% takes 4.0 s.

   Times grow with entry size for every format that has to restart decoding from the start (xz,
   7z, compressed RAR, zstd). A 4 GB film in 7z would need tens of seconds to seek back. Fixing
   this needs either seek points the formats don't provide or a disk cache, which R5.4 forbids
   as a default; I built neither. T3 passes because the fixture files are small.
6. **Formats and methods not supported** (T15, archives from other tools):
   - 50 files in formats the library does not claim. These are left alone, as files.
   - 42 archives "partly unsupported": the readable entries are equal to the reference tool's;
     the rest are skipped with a warning. Unsupported are:
     - 7z filters BCJ/BCJ2/ARM/PPC/SPARC/Delta, and PPMd and bzip2 inside 7z;
     - zip methods 12 (bzip2), 14 (LZMA) and 98 (PPMd).
   - 28 encrypted archives are skipped.
   - One corrupt tar is skipped.
7. **Accepted Basic-mode differences** (spec 1a): no Download; other devices stream through the
   server; archive items stay listed if the plugin folder is deleted by hand (T20 checks the
   recovery path).
8. **Interpretations I made** (each in DECISIONS.md):
   - **T17:** "all other tests still pass" is read as "nothing changes beyond the failed feature's
     own effect".
   - **T15:** server log errors count against an archive only if the same file extracted to a
     plain folder does not cause them too.
   - **T6:** the libraries exist before the "before install" snapshot. Two scans settle the
     server first, and I proved without any plugin that a second scan adds exactly the two
     root-folder posters that otherwise showed up as "added".

## Timing: T3 through the server (run 10)

Times are measured through Jellyfin (`/Videos|Audio/{id}/stream` with a Range header), max and
median over each variant's media items. All 32 variants meet the targets (also in the writable
configuration and in T8's 28-variant rerun). Slowest per class:

| Class | Variants | Start max | Seek forward max | Seek back max |
|---|---|---|---|---|
| stored | 10 | 0.029 s | 0.029 s | 0.027 s |
| compressed | 13 | 1.777 s (tar-xz) | 0.908 s | 1.453 s (tar-xz) |
| nested-stored | 2 | 0.095 s | 0.059 s | 0.020 s |
| nested-compressed | 7 | 0.356 s | 0.378 s | 0.301 s |

Full table per variant: `python3 scripts/acceptance/timing_table.py docs/acceptance-run10/T3_timings.json`.
T12: a 4.3 GiB stored tar entry reads at start / past 4 GiB / end in 0.078 / 0.017 / 0.014 s.

## Timing: archive library with one large file

The setup is in [BENCHMARKS.md](BENCHMARKS.md): one 387 MB video packed in each format, a cold
process per run, three runs per format. Medians below, all reads byte-equal to the original.
This machine is shared and noisy: single runs were up to 3x slower. A build from the first
benchmark's commit showed the same outliers, so they are not a regression.

| Archive | First byte | Jump to 50% | Back to 25% | Back to 10% | Peak memory | T3 target |
|---|---|---|---|---|---|---|
| zip / rar / nested zip, stored | 92-102 ms | <1 ms | <1 ms | <1 ms | 0 MB | met |
| zip deflate | 115 ms | 309 ms | 0.5 ms | 1.7 ms | 5.7 MB | met |
| tar.gz (and nested in zip) | 792 (861) ms | 2 ms | 1 ms | 2 ms | 6.3 MB | met |
| tar.zst | 743 ms | 164 ms | 90 ms | 40 ms | 130 MB | met |
| rar compressed | 219 ms | 2.9 s | 1.5 s | 610 ms | 108 MB | met |
| tar.xz | 6.5 s | 2.6 s | 1.2 s | 410 ms | 36 MB | **missed** |
| 7z LZMA2 | 107 ms | 8.3 s | 4.0 s | 1.3 s | 102 MB | **missed** |
| tar.bz2 | 53.8 s | 243 ms | 246 ms | 121 ms | 13.6 MB | **missed** |

## Memory and disk (T13, run 10)

| | plain/ run | compressed + nested run |
|---|---|---|
| Peak server memory (RSS) | 498 MB | **1414 MB** (limit ~754 MB: **fail**) |
| Growth of data/cache/temp | 6.6 MB | 40.3 MB (+33.7 MB, limit +50 MB: pass) |
| Plugin-owned bookkeeping on disk | 0 MB | 0 MB (cap 50 MB: pass) |
| Extracted media copies anywhere | none | none |
| **Artwork copied from archives** | 0 | **684,390 bytes** (status page agrees) |

Artwork is reported separately from the 50 MB bookkeeping cap, as the owner asked (it is still
part of the growth figure). It is controlled by the setting "Use artwork found inside archives"
(on by default). Any single image over 10 MB is skipped with a warning; R5.4-artwork tests this
with an 11 MB poster. Turning the setting off removes the copies at the next restart. The test
server left running holds 1,036,362 bytes of copied artwork across its 88 libraries.

## The fixtures' ctime, and the run that never touches them

**What changed ctime before the snapshots were re-recorded.** treeguard records content hash,
size, mode, owner, mtime and ctime for every fixture entry. The suite runs its configurations
"media read-only for the server" and "media writable" by chmod-ing every entry of `plain/`,
`archived/` and `edge/` (`set_fixture_permissions`): read-only at the start of the first, write
bit back at the start of the second and in `finally`. A chmod always sets ctime to "now", and
nothing can set it back, so after every run the canonical snapshots differ in ctime and only
there. Before each re-record, the suite's `verify_canonical_except_ctime()` proves that content,
size, mode, owner and mtime of all 574 entries equal the canonical snapshots; it refuses to
re-record otherwise.

The same happened twice by my hand today. Stopping a run with SIGTERM skipped the suite's
`finally`, which left all 574 entries read-only. treeguard failed on mode and ctime only. I
restored the modes, ran the same proof and re-recorded. The suite now turns SIGTERM/SIGHUP into a
normal exit, so its clean-up runs (checked with a stand-in process). Both incidents are in
DECISIONS.md.

**The untouched run (T4-untouched, first test of every run).** Before any chmod, the suite
packages and installs the plugin, adds all 32 variants and the edge cases as libraries, scans,
and plays 191 media items (start, middle, end, one transcode and one remux per variant). It never
moves, copies over or chmods a fixture. It then verifies the fixtures **strictly, ctime included**,
against the canonical snapshots:

> T4-untouched PASS: ... strict verify against the canonical snapshots, ctime included:
> treeguard: OK - 23 entries identical in /tmp/jf-fixtures/plain; OK - 524 entries identical in
> /tmp/jf-fixtures/archived; OK - 27 entries identical in /tmp/jf-fixtures/edge

It passed in runs 6, 7, 8, 9 and 10. After run 10, a plain `treeguard verify` on all three trees
is also OK.

## Owner conditions (SPEC_QUESTIONS 3 and 4): status

- **Loopback listener** (R5.7-listener, R5.7-listener-lifecycle: pass):
  - Bound to 127.0.0.1 only. There is no connection on this machine's non-loopback addresses or
    on ::1.
  - Every request needs the token. Missing, wrong or wrong-length tokens are refused (404). Other
    methods get 405. GET with a range returns 206 and HEAD returns 200, only for entries of
    archives inside library folders; an archive outside them gets 404.
  - The token appears in no plugin log line.
  - A taken port at start-up is an error in the log and on the settings page, the listener does
    not switch ports, and freeing the port recovers.
  - The listener stops on disable without a restart, and on uninstall.
  - It is described in the README and the user guide.
- **NFO:** leftover temp folders are removed at start-up (tested with a planted one) and on
  uninstall.
- **Artwork:** see the memory and disk section above.

## Deviations and assumptions

- **Licensing:** compressed RAR, LZMA/LZMA2, xz and zstd use the SharpCompress that ships with
  Jellyfin, never bundled ([DEPENDENCIES.md](DEPENDENCIES.md)). If it is missing, the format is
  skipped with a warning (T8).
- **Build:** the server and web client were built from source, because the prebuilt downloads
  redirect to hosts this sandbox blocks ([BLOCKED_HOSTS.md](BLOCKED_HOSTS.md)). api.nuget.org was
  briefly unreachable today; nothing was worked around.
- **Memory rules:** after an earlier out-of-memory kill I used one heavy job at a time, `-m:1`,
  and node capped at 2 GB. I broke the one-job rule once (a build during run 8). That run was
  stopped and its T11/T13 discarded; the full story is in DECISIONS.md.
- **The 2026-12-06 report** said the plugin was blocked ([BLOCKERS.md](BLOCKERS.md), now marked
  historical). The owner then changed the spec to Basic mode plus optional Full mode, and this
  report replaces it.

## Check by hand at http://localhost:8096

- **Server:** the suite's main test server, Jellyfin 12.4 with the 12.4 web client, data in
  `/var/tmp/acc/main`. Start it with `scripts/acceptance/server.sh start /var/tmp/acc/main` if the
  container restarted.
- **Login:** user `admin`; the password is random, `cat /var/tmp/jf-admin-password` inside the
  container.
- **Plugin:** Archive Folders 0.1.0.0, Active, Basic mode, listener on 127.0.0.1:40627, no error.
- **Libraries (88):** `Movies plain` / `Shows plain` / `Music plain` are real folders. Each of the
  32 archive variants (zip, rar, 7z, tar.*, split sets, nested...) has the same libraries made
  from archives. The four single-file variants (`single-gz/bz2/xz/zst`) have Movies only. Compare
  any of them with the plain ones: same items, metadata, subtitles, artwork, playback and
  seeking. The edge cases (`/tmp/jf-fixtures/edge`) are tested by T7 on its own server and are
  not in this one.
- **Settings:** Dashboard > Plugins > Archive Folders shows the mode and why, the listener port,
  the formats, the features and the artwork bytes.

## Where things are

- [STATUS.md](STATUS.md) (resume point), [DECISIONS.md](DECISIONS.md),
  [SPEC_QUESTIONS.md](SPEC_QUESTIONS.md) (5 and 6 are open), [USER_GUIDE.md](USER_GUIDE.md),
  [BENCHMARKS.md](BENCHMARKS.md), [T15_RESULTS.md](T15_RESULTS.md), [adr/](adr/).
- Plugin zip and manifest: `dist/` (git-ignored; `scripts/package.sh 0.1.0.0`).
- Fixtures `/tmp/jf-fixtures`, T15 archives `/tmp/t15/sharpcompress`, bench data
  `/var/tmp/bench`, test servers `/var/tmp/acc`. All are outside the repository and can be
  recreated with the scripts.
