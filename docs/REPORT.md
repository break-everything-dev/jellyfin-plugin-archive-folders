# Report: archive folders for Jellyfin

Date: 2026-12-06. Target: Jellyfin 12.4 (built from source, `v12.4` / 83d0d0e7).

## ⚠ Blocked: there is no plugin. Acceptance tests: 0 passing, 15 failing

**The Phase 1 gate failed** (spec section 4). R4 says an archive must be indistinguishable from
a folder, including downloads, trickplay, subtitles, images, playback on every client and clean
removal. R1 allows the public plugin API only. In Jellyfin 12.4 those features require the
media to be a real file at the item's path. The only ways to get real files are:
- extraction to disk (forbidden by R5.4);
- a mount (forbidden by R1.3/R1.4);
- patching the server (forbidden by R1.2).

The evidence, with server line numbers and measured differences, is in
[BLOCKERS.md](BLOCKERS.md). The options considered are in [adr/0001-architecture.md](adr/0001-architecture.md).

As the kickoff prescribes, plugin feature work stopped at the gate (Phases 3 and 5 were not done).
The host-independent archive library (Phase 2) is not blocked, so I finished and tested it.
Question 1 in [SPEC_QUESTIONS.md](SPEC_QUESTIONS.md) asks you how to proceed.

### Acceptance results (`scripts/acceptance/run.sh`)

```
T1   FAIL no plugin package or manifest to install through (cannot run: no plugin package in dist/ (Phase 1 gate failed, docs/BLOCKERS.md))
       build exit 0, warnings 0; unit tests (library): Passed!  - Failed: 0, Passed: 62, Skipped: 0, Total: 62
T2-T14 FAIL cannot run: no plugin package in dist/ (Phase 1 gate failed, docs/BLOCKERS.md)
T4     (context) treeguard: OK for plain (17 entries), archived (522), edge (27)
T15  FAIL cannot run: no plugin package in dist/; library-level run below
       library level: PASS 76, FAIL 0, encrypted skipped 28, partly unsupported 42, other skipped 2, not claimed 50
PASSED 0  FAILED 15  (of 15)
```

Every test is counted as failing because none can run against a plugin ("a test that cannot run
counts as failing"). The "context" lines show results at library level. They are evidence for the
library, **not** passes.

## What fails or is unproven (read this first)

| Item | State |
|---|---|
| Plugin package, manifest, install/uninstall (T1, T5, T6, T10) | **Not built.** No `dist/`, no settings page, no `OnUninstalling` cleanup. |
| R4.2 downloads | **Blocked**: `LibraryController.GetDownload` serves `PhysicalFile(item.Path)`; archive items get HTTP 400 (BLOCKERS B1). |
| R4.2 trickplay | **Blocked**: `TrickplayManager.cs:409` needs `File.Exists` (B2). |
| R5.3 removal after manual plugin deletion | **Blocked, shown by experiment**: archive items stay listed and unplayable (404) after restart and two scans (B3, `docs/spike/manual-removal-orphans.txt`). |
| R4.2 direct play on clients other than the server machine | **Blocked**: the item path is a loopback URL; the web client refuses `127.0.0.1` sources off the server machine (B4). |
| R4.2 external subtitles, images, NFO/local artwork | Missing in the spike; server skips non-file items (B5). A plugin could perhaps re-implement them; **unproven**. |
| Episode/season numbers, album artist, MusicArtist type | Missing in the spike (B6). Probably fixable; **unproven**. |
| T3 end-to-end start/seek times through a server | **Not measured**. Only library-level times exist (below). |
| tar.bz2 listing speed | **Misses T3**: 53 s to list a 387 MB tar.bz2 (own bzip2 decoder ~7 MB/s). |
| tar.xz first byte and 7z LZMA2 seeks | **Miss T3**: tar.xz first byte 6.0 s; 7z seek back to 25% 3.9 s (target 2 s); both get worse with file size. |
| 7z filter chains (BCJ/ARM/Delta + LZMA), PPMd, zip methods other than store/deflate | Skipped as unsupported, with a reason per entry. 7z+BCJ is arguably "7z LZMA" (R3.1); 7-Zip uses BCJ for executables, not media. |
| R3.4 per-format "unavailable" at plugin start-up and on the settings page | Library side only (`HostDecoders.Check`, `FormatRegistry.UnavailableReason`); T8 not run. |
| Disk writes by the spike server | The spike writes nothing by design. I did **not** audit the server's data/cache directories for it. |
| Old test password in git history | Commit 9cd87ac has a hard-coded password for the throwaway sandbox test server. Since 7225d7d it is generated outside the repo. History is not rewritten (house rule). |

## What works (library level), with the command that shows it

All commands are run from the repository root, with fixtures in `/tmp/jf-fixtures`.

- **Build**: `cd src && dotnet build Jellyfin.Plugin.ArchiveFolders.slnx -c Release -m:1` → 0 warnings, 0 errors.
- **Unit tests**: `dotnet test src/ArchiveFolders.Core.Tests/ArchiveFolders.Core.Tests.csproj -c Release`
  → `Passed! - Failed: 0, Passed: 62`.
  - Every one of the 32 `archived/` fixture variants (zip, rar 4/5 incl. old volume naming, 7z,
    tar families, single files, split sets, nested combinations) presents the same tree, with
    the same SHA-256 per file, as `plain/`.
  - The `edge/` fixtures:
    - The 512 MiB bomb is read within a 64 MB cap.
    - The 12-deep archive is cut at depth 8 with a warning.
    - Traversal and absolute names, symlinks, and corrupt, empty, encrypted and incomplete
      sets produce warnings and expose nothing.
    - The `.par2`/`.sfv` files are ignored and the `.cbz` stays untouched.
    - The real folder wins a name collision.
    - No temp files are written.
  - Byte-split archives (`x.rar.001`, `x.split.001`) are read correctly.
- **T15 at library level**: `python3 scripts/t15/run.py /tmp/t15/sharpcompress/tests/TestArchives/Archives src/ArchiveFolders.Probe/bin/Release/net10.0/ArchiveFolders.Probe.dll docs/T15_RESULTS.md`
  - Result: 76 archives equal to 7z/unrar/bsdtar (names, sizes, bytes), **0 fail**.
  - Encrypted and unsupported archives are skipped cleanly.
  - Details are in [T15_RESULTS.md](T15_RESULTS.md); the data source and licence are in [TEST_DATA.md](TEST_DATA.md).
  - Bugs this found and fixed:
    - 7z empty-stream files;
    - tar hard links;
    - truncated RAR headers that were accepted;
    - byte-split archives with no archive suffix.
- **Fixtures untouched**: `python3 scripts/treeguard.py verify /tmp/jf-fixtures/<tree> /tmp/jf-fixtures/snapshots/<tree>.json`
  → OK for plain, archived and edge. Run after every step that read them.
- **Scale (T12 at library level)**:
  - A 4.5 GiB stored ZIP64 reads with sub-millisecond seeks, and its whole-entry SHA-256 equals
    the original.
  - 500 archives are listed and fully read in 230 ms.
- **Spike against the real server** (`spike/`):
  - Stored zip, deflated zip and zip inside zip all appear as Movie/Series/Episode/Album items
    and get probed.
  - Mid-file range reads through `/Videos/{id}/stream?static=true` return 206 with bytes equal
    to the originals.
  - The HLS transcode playlist works.
  - Outputs are in [spike/](spike/).

## Start and seek times per format (library level)

From [BENCHMARKS.md](BENCHMARKS.md): a 387 MB generated video, one cold process per archive,
every read byte-compared with the original. These are library times only, not end-to-end server
playback.

| Archive | First byte | Back to 25% | Back to 10% | Jump to 50% | Peak memory | T3 |
|---|---|---|---|---|---|---|
| zip stored / rar stored / zip in zip | 69–80 ms | <1 ms | <1 ms | <1 ms | 0 | met |
| zip deflate | 87 ms | 0.6 ms | 1.5 ms | 342 ms | 5.7 MB | met |
| tar.gz (also nested in zip) | 748 ms | 0.5 ms | 1.5 ms | 1.6 ms | 6.3 MB | met |
| tar.zst | 670 ms | 81 ms | 36 ms | 127 ms | 130 MB | met |
| rar compressed | 199 ms | 1 459 ms | 611 ms | 2 878 ms | 108 MB | met (scales with size) |
| tar.xz | **6 040 ms** | 1 207 ms | 410 ms | 2 426 ms | 36 MB | **missed** |
| 7z LZMA2 | 86 ms | **3 942 ms** | 1 269 ms | 8 180 ms | 102 MB | **missed** |
| tar.bz2 | **53 162 ms** | 248 ms | 130 ms | 248 ms | 13.6 MB | **missed** |

The first byte includes opening and listing the archive; for tar formats listing decodes the
whole stream. Formats without seek points restart from the start, so their seek times grow with
the file size.

## Deviations and assumptions
- **Gate interpretation.** The kickoff says "stop feature work"; spec section 4 says "finish
  everything else". I built no plugin features and finished the unblocked library (SPEC_QUESTIONS 1).
- **Acceptance counts.** All 15 tests are counted as failing; library-level results are shown
  only as context (SPEC_QUESTIONS 2).
- **Licensing.** The host's SharpCompress is used for compressed RAR, LZMA/LZMA2, xz and zstd,
  and is never bundled: its RAR code carries the unRAR restriction ([DEPENDENCIES.md](DEPENDENCIES.md)).
- **Names.** Non-UTF-8 names decode as Latin-1 (tar) or CP437 (zip without the UTF-8 flag).
  Backslashes in zip names count as separators, so `..\` traversal is caught.
- **Tar hard links.** A hard link to an earlier entry of the same archive is a file with that
  entry's bytes. Symlinks are never followed.
- **Split pieces.** A numbered split set with no archive suffix is identified by content. RAR
  pieces count as volumes only when each one starts with a RAR signature.
- **Sandbox build.** The server and web client were built from source, because the prebuilt
  downloads redirect to blocked mirrors ([BLOCKED_HOSTS.md](BLOCKED_HOSTS.md)).
- **Container limits.** The container's real memory cap is 6 GiB. After one out-of-memory kill,
  I ran one heavy job at a time, used `-m:1` and a 2 GB node heap, and ran webpack on 3 CPUs.

## Check by hand at http://localhost:8096
The test server is running: Jellyfin 12.4 with the 12.4 web client, data in `/var/tmp/jf-owner`,
started by `scripts/acceptance/server.sh`. It has the **spike** plugin installed (evidence
only, not a deliverable).
- User `admin`. The password is random; show it with `cat /var/tmp/jf-admin-password` inside the container.
- Compare **Movies (plain folders)** with **SPIKE Movies (zip archives)**:
  - Both list the same movies and both play.
  - The archive versions have no Download action, no thumbnail image, no trickplay on the
    seek bar, and Big Buck Test has no English subtitle.
  - Trickplay was enabled for these two libraries and the server's trickplay task was run: the
    plain movies got trickplay; Big Buck Test and Sintel Test from archives did not.
  - "Loose Movie" is a plain file in both libraries, so it behaves normally in both.
- **SPIKE Shows (zip archives)** and **SPIKE Shows (zip inside zip)**: the episodes have no
  episode numbers.
- **SPIKE Music (zip archives)**: "Test Artist" is a plain folder, not an artist.
- From another device, or by your machine's LAN address rather than localhost, an archive item
  will not direct play; it falls back to streaming (B4).
- Note: the spike's byte controller is anonymous (`/ArchiveFolders/v/...`). That is fine for
  this sandbox, but it is one reason the spike is not a product.

## Where things are
- [STATUS.md](STATUS.md) (resume point), [DECISIONS.md](DECISIONS.md), [RESEARCH_ANSWERS.md](RESEARCH_ANSWERS.md), [ENVIRONMENT.md](ENVIRONMENT.md)
- Library: `src/ArchiveFolders.Core`; tests: `src/ArchiveFolders.Core.Tests`; tool: `src/ArchiveFolders.Probe`
- Fixtures `/tmp/jf-fixtures`, T15 data `/tmp/t15/sharpcompress`, bench data `/var/tmp/bench`,
  `/var/tmp/t12` (all outside the repo and recreatable with the scripts named above).
