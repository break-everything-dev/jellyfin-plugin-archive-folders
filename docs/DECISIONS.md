# Decisions log

- 2026-12-06 Target Jellyfin 12.4 (latest stable tag `v12.4`, commit 83d0d0e7), NuGet `Jellyfin.Controller`/`Jellyfin.Model` 12.4.0, `net10.0`.
- 2026-12-06 Server and web client built from source at `v12.4` because the binary mirrors are blocked (docs/BLOCKED_HOSTS.md). jellyfin-ffmpeg 8.1.3-2 (the package 12.4 recommends) from its GitHub release.
- 2026-12-06 `rar` 7.01 (Debian non-free) cannot write RAR4; the fixture script's `rar-multivolume-old` variant needs `-ma4`. A wrapper (`/opt/rarwrap/rar`) sends only `-ma4` invocations to rar 6.24 from rarlab.com, everything else to rar 7.01. With it nothing in `SKIPPED.txt`.
- 2026-12-06 Compressed RAR and 7z LZMA/LZMA2 decode through the host's SharpCompress 0.50.4 (shipped with Jellyfin 12.4); nothing of it is bundled (its RAR code carries the unRAR licence restriction, R6.5). RAR and 7z headers and stored entries are parsed by our own code.
- 2026-12-06 Test libraries disable remote providers by listing only local fetchers in TypeOptions (an empty list means "all enabled" in 12.4, ProviderManager.cs:563).
- 2026-12-06 **Gate failed** (ADR 0001, BLOCKERS.md): downloads, trickplay, local metadata, off-server direct play and R5.3 removal are bound to real file paths in 12.4. Plugin feature work stopped; the host-independent library is completed (SPEC_QUESTIONS 1).
- 2026-12-06 Tar hard links to earlier entries of the same archive are files with the target's bytes (what extraction to a folder gives, R4.1); symlinks stay ignored (R5.5).
- 2026-12-06 A numbered split set whose joined name has no archive suffix (`name.split.001`...) is identified by content; its folder is the joined name minus its last extension. RAR pieces are volumes only if each starts with a RAR signature, otherwise one byte-split archive.
- 2026-12-06 After an out-of-memory kill: one heavy job at a time, `dotnet -m:1`, node heap 2 GB, xunit serial.
- 2026-12-06 Decision (spec section 1a): one plugin, Basic and Full modes. No `/dev/fuse` and no `fusermount3` in the sandbox, so Full-mode tests are reported "not run" (T16).
- 2026-12-06 ADR 0002 (Basic mode): item paths point at a plugin-owned listener on 127.0.0.1 with a stored port and secret token, so server port/base-URL changes touch no item (R7.6; SPEC_QUESTIONS 3). Mirrored features (episode numbers, audio tags, external streams, images, local artwork, NFO, trickplay) each run behind a guard that turns that feature off alone (R7.5).
- 2026-12-07 Plugin services are discovered by the server for resolvers, ignore rules, providers and post-scan tasks (ApplicationHost.GetExports); only shared singletons and hosted services are registered in DI, to avoid double instances.
- 2026-12-07 The loopback listener is a second Kestrel (WebApplication.CreateEmptyBuilder + UseKestrelCore) bound to 127.0.0.1 only; requests without the token prefix get 404; range handling is ASP.NET's own (Results.Stream with enableRangeProcessing).
- 2026-12-07 Music artist / multi-disc album typing is mirrored in the plugin resolver because MusicArtistResolver and MusicAlbumResolver look into sub-folders with the server's own directory service (B6).
- 2026-12-07 ffprobe's first-frame details (`-show_frames -only_first_vframe`, which gives RefFrames and the HDR10+ flag) are asked only for file-protocol items by the server (MediaEncoder.cs:517); the plugin runs the server's ffprobe the same way on the loopback URL and merges those two fields.
- 2026-12-07 Embedded lyrics inside archived audio are not saved: LyricManager would write the .lrc next to the media, i.e. into the archive's virtual folder. Listed as a limitation.
- 2026-12-07 The missing-dependency test (T8) hides a host type through the environment variable ARCHIVEFOLDERS_TEST_MISSING_TYPES, read by the real availability check, so the real warning path runs.
- 2026-12-07 Disable and uninstall: the server calls no plugin hook on disable, so the plugin checks its own manifest status at shutdown (IPluginManager, public) and removes its items when it is Disabled or Deleted; uninstall also runs OnUninstalling.
- 2026-12-07 Numbered sets whose first piece has a "video" extension to the server (`.001` is in NamingOptions.VideoFileExtensions, so the multi-file video resolvers took `X.7z.001` / `X.mkv.001` before any plugin resolver): the ignore rule hides such a set and the synchroniser creates its item under the same parent.
- 2026-12-07 Archive items are refreshed in the server's own order (Folder.RefreshChildMetadata: containers such as Series/MusicAlbum bottom-up through IMetadataContainer.RefreshAllMetadata), which fixed artist run time and season year differences.
- 2026-12-07 Fixtures: Big Buck gets three chapters, poster/fanart/NFO; the show gets poster + tvshow.nfo; the album gets folder.jpg. Without them T2 compared empty chapter, artwork and NFO data (vacuous). make-fixtures.sh uses /opt/rarwrap when present (rar-multivolume-old needs rar 6 for RAR4).
- 2026-12-07 T2 dump made stricter: every *ImageTag/*ImageTags field is compared by presence/count (the values are MD5(item path + image date), ImageProcessor.GetImageCacheTag, so only presence is comparable); Studios/ArtistItems/AlbumArtists are compared by name (they were dropped); all image types are requested. The control library is restricted to the top-level names the variant holds (single-gz and raw-split-file hold one movie).
- 2026-12-07 Trickplay (R7.4 required): mirrored with ITrickplayManager.CreateTiles/SaveTrickplayInfo and IMediaEncoder.ExtractVideoImagesOnIntervalAccelerated, as a provider during scans and a daily task, because TrickplayManager stops at File.Exists(mediaSource.Path). Tiles always go to the metadata folder (nothing is written into archives), whatever "save trickplay with media" says; listed as a limitation.
- 2026-12-07 Local artwork: an ILocalImageProvider ports LocalImageProvider/EpisodeLocalImageProvider over the archive listing. The server converts any non-local image into a metadata-folder copy on save, so a loopback image path churned (duplicate backdrops found by the stricter T2). The artwork entry (images up to 50 MB, never media) is copied to a fixed name in the item's metadata folder and refreshed when the entry changes; the folder is removed with the item.
- 2026-12-07 NFO: the server's own NFO readers (ILocalMetadataProvider from IProviderManager.GetMetadataProviders, asked for a file-protocol stand-in item because the list filters out non-file items) parse copies of the .nfo files (text, at most 1 MB) in a private temp folder deleted right after. Applied before the refresh (ids, lock) and again after the merge so NFO values win over online ones as for a local NFO; the merge mirrors MergeBaseItemData for the fields an NFO sets.

## 2026-12-07 (acceptance run 1 follow-up)
- **Idle decoder sessions are evictable.** Run 1 T3: tar-zst returned 404 because "Decompression
  memory cap of 256 MiB reached" with a 2 MiB zstd window. The cause was up to 32 cached archives, each
  keeping up to 3 idle decoders as fixed (unevictable) reservations. Idle sessions are now parked
  as evictable reservations (LRU together with seek points) and pinned only during a read;
  the evictor clears the slot so the buffers are freed. Unit test
  `IdleSessions_OfOtherSources_AreReclaimed_WhenTheCapIsReached`.
- **Decompression bombs are skipped with a warning** (R5.5, conservative reading): files that
  expand more than 100x and over 64 MiB in total. Before this change the 512 MiB zero-filled
  edge fixture was listed as a movie, and ffprobe logged an ERR on it. Real media is close to 1:1.
  The unit test that expected the bomb to be listed was changed to expect the warning. A new test
  streams the bomb with the check raised and confirms it stays inside the memory cap.
- **T7 comic check on a books-only library.** With `edge/` in both a movies and a books library,
  Jellyfin 12.4 *without the plugin* gives no Book: the shared folder is resolved once, as movies
  (checked on a vanilla server, 2026-12-07). The check itself is unchanged; the harness now
  scans a books-only library first, then the movies library. With the plugin, `Comic 001.cbz`
  is a Book (verified on the dev server).
- **nested-depth3 gains a show** (`zip > tar > mkv.gz`), so T3's transcode and remux sessions
  have video in every variant. Before, the variant held music only, and T3 could not be met.
- **Harness robustness.** A crashing test now records a FAIL for that test, and the suite carries on.
  Tests that never ran are counted as FAIL, and test servers are always stopped. In run 1, a
  harness bug (copying read-only fixtures, then deleting from the copy) aborted the run after T7
  and left a server on :8096.
- **T16 page wording.** The page asked for confirmation, but its text said "re-creates" where the
  check looks for "re-created". The page text was changed, not the check.

## 2026-12-07 (acceptance run 2 follow-up)
Run 2 results: T1 FAIL (1 unit test), T2, T3, T7, T16 and T18 PASS; T4, T8, T9, T12, T13, T14,
T15, T17 and T19 FAIL; T5 and T11 crashed. Causes and fixes:
- **Format-level dependencies (T8).** Hiding the host LZMA decoder also broke 7z-store and 7z-split,
  because 7z headers are LZMA-compressed by default. Archives with some LZMA entries were also shown
  without them. Now the 7z format depends on `LzmaStream` and RAR on `RarArchive`: if one is
  missing, the whole format is "unavailable", and its archives are skipped with a warning naming
  the missing type. The harness's affected set is now every variant holding 7z at any level (spec:
  "that format is skipped").
- **T17 criterion.** With feature F failing, F's own output is legitimately absent (e.g. "Test Artist"
  becomes a plain Folder), so comparing other variants in full with `plain/` could never pass. Now
  the sample variant's differences from `plain/` define F's effect. Every other variant (all refreshed
  the same way) must differ in exactly those ways and no others. F must be off with its warning, and
  playback must pass. This reads "all other tests still pass" as "nothing beyond F changes";
  noted as an interpretation.
- **T15 log errors.** The server logs probe errors for non-media `.bin` files (a video extension in
  12.4), real files included (`adc_*.bin`). The harness now scans a control library of the same
  archives extracted by `7z`; an archive item's error counts only if its extracted twin has none.
- **T4 / treeguard ctime.** The suite's chmod for the read-only/writable configurations moves ctime.
  The canonical snapshots then failed on ctime alone: all 574 entries, with content, size, mode,
  owner and mtime equal, checked field by field. The suite now verifies the canonical snapshots
  strictly before it starts, takes a per-configuration snapshot after its chmod, and runs T4
  strictly against that. At the end it proves equality except ctime before re-recording the
  canonical snapshots. The same proof was run by hand for run 2, and the snapshots re-recorded
  (treeguard verify OK on all three trees afterwards).
- **Harness bugs fixed:**
  - the lifecycle/T11/T13 servers started while the main server held :8096 ("package was not
    installed");
  - T12 created an empty folder with the archive's name (the plugin rightly let the real folder win);
  - read-only copies of fixtures in T9 and T14;
  - a stale API client after restarts in T17 (401);
  - the unit-test output is now kept;
  - T19 reports the watch states when they differ.
- **Unit test MappingTests** no longer limits nested-depth3 to Music (the fixture has Shows now).

## 2026-12-07 (acceptance run 3 follow-up)
Run 3: T1, T2, T3, T7, T12, T16 and T18 PASS. Plugin bugs found and fixed:
- **Stale archive root after a type change (T14, T8):** with nested archives switched back on, the
  archive resolved to a Movie, but the old Folder root stayed (the server never removes
  non-file children). SyncRoot now resolves each root as the server would. If the archive now
  resolves to another item, and that item exists, the old root is deleted. Reproduced and verified
  on the dev server (off → on gives the same items as before).
- **Libraries added while the server runs had no file watchers (T9):** the watchers now follow
  the library list (on start, on every new collection folder, and every 30 s).
- **Dashboard/API full refresh never probed archive items:** the server only probes non-file
  items when `EnableRemoteContentProbe` is set, and the API never sets it, so archive media info,
  tags and streams were not re-read the way a real file's are. A last-order provider now queues
  the same refresh with probing on, for archive items only. The shared options object is never
  changed: parallel refreshes of genuinely remote items keep the server's default.
Harness fixes:
- `Server.start` refuses a busy port, and a crashed test stops the servers it left behind. In run 3,
  T5's crash left its server on :8096, and the T11, T13 and writable-configuration installs went
  to it.
- `plugin()` prefers the Active, newest entry.
- T3 pairs items with plain files by path (from the plugin URL), not by item hierarchy, which a
  failing feature legitimately changes.
- T17 refreshes the plain libraries exactly like the variants, and re-checks the settled state
  once if a spread appears.
- `wait_monitor` waits the server's own LibraryMonitorDelay (60 s) plus 30 s. In run 3 the folder
  side itself had not settled after the old fixed 40 s.
- The T15 control extracts archives in sub-directories too.

## 2026-12-07 (acceptance run 4 follow-up)
Run 4: Basic 10 pass / 10 fail (T14 now passes). Causes and fixes:
- **Replace-all refresh (T17 restore, T8-T2).** "Replace all metadata" sets RemoveOldMetadata: for
  a real file the server then keeps only what local metadata (NFO) gives, so ProductionYear, episode
  numbers etc. become empty when the NFO lacks them (seen on plain/: Sintel year, episode numbers).
  Archive items kept the old values, because the server's merge never runs for them (no probe in
  that refresh, so no update). The plugin's NFO step now clears the same fields MergeBaseItemData
  replaces: always for video items (a real video always gets a probe update), only with an NFO for
  folders and audio (which the server does not merge without one; Music matched as is). Checked on
  the acceptance server: after a replace-all refresh of plain, zip-store and tar, all six
  zip-store/tar libraries equal plain/ (0 differences).
- **T17 order.** T17's replace-all refreshes change plain/ too, and T8-T2 compared against that
  afterwards. T17 now runs last among the main-server tests.
- **Assembly version (T5/T10 404).** The server reported the plugin as 0.0.0.0 (it takes the
  version of a loaded plugin from its assembly), so Disable/Uninstall by version found nothing.
  `package.sh` now stamps AssemblyVersion and FileVersion with the package version. A plugin bug,
  not a harness one: the dashboard showed the wrong version too.
- **Harness:** T7 waited for a library removal's scan that had not started (now an explicit scan);
  a second login from the same device revoked the suite's token (T9/T19 401; the client now logs
  in again once on a 401); T13 needed the plain library only as a pairing fallback (now lazy).

## 2026-12-07 SPEC_QUESTIONS 3 and 4 settled
- **3 (loopback listener): approved.** R5.7 means nothing leaves the machine: no outbound
  connections, no telemetry. The listener is allowed on these conditions:
  - bound to 127.0.0.1 only;
  - every request needs the token;
  - it serves only GET and HEAD (with ranges) for entries of archives inside configured library folders;
  - the token is never logged;
  - if the stored port is taken at start-up, a clear error goes to the log and the settings page,
    with no silent port switch;
  - it stops on disable and uninstall.
  Required tests: a missing or wrong token is refused, and the listener is not reachable on a
  non-loopback address. The user README must describe it.
- **4 (NFO and artwork): approved.** R5.4 is about media data and disk space.
  - NFO: allowed as described; leftover temp folders are also removed at start-up and on uninstall.
  - Artwork: allowed, but it uses disk. Add a setting "Use artwork found inside archives" (default
    on), skip any single image over 10 MB with a warning, and report the total bytes of copied
    artwork in T13 and REPORT.md, separately from the 50 MB bookkeeping cap.
- REPORT.md must also explain exactly what changed the fixtures' ctime before the treeguard
  snapshots were re-recorded, and include one run where the plugin scans and plays archives that
  the harness never moves or chmods, verified against a snapshot that includes ctime.

## 2026-12-07 Conditions implemented; T13 memory diagnosis
- Listener: other methods get 405. A taken port is now an error in the log and on the settings
  page, and the listener does not start. It no longer moves silently: archive item paths contain
  the port, so a move would orphan items. The administrator frees the port or changes it on the settings
  page, which warns that items are re-created. The listener stops on uninstall at the request, and
  on disable within 30 s (the server has no disable hook; a timer reads the plugin's status). The
  token is redacted from every plugin log line, exceptions included (LogSafety). The server's own
  log lines with item paths are a new question (SPEC_QUESTIONS 5).
- Artwork: "Use artwork found inside archives" (default on). Images over 10 MB are skipped with one
  warning each. Copied bytes are shown on the settings page and measured by T13 from disk. Turning
  the setting off deletes the copies at the next restart; uninstall deletes them too. Leftover NFO
  temp folders are removed at start-up and on uninstall.
- T4-untouched: before anything else, the suite scans and plays every variant and the edge cases
  without any chmod, copy-over or move of the fixtures, then verifies them strictly against the
  canonical snapshots, ctime included.
- **T13 memory diagnosis (run 5: 1290 MB peak vs 511 MB on plain/, allowed +256).**
  - The harness's plain run has 3 libraries; the archive run has 66. A plain-folder control with the
    same 66-library shape peaked at 538-573 MB, so about 700 MB is really the plugin's.
  - Measured with dotnet-counters, a heap dump, and a malloc-tracing LD_PRELOAD shim (diagnostic
    only, never shipped). Two parts:
    1. **Managed garbage.** Decoder buffers are large objects that live until a full collection;
       the GC heap reached about 1 GB against 74 MB for the control. The budget now counts released,
       uncollected bytes against the cap and asks for a full collection when they would exceed it.
       The GC peak fell to about 400-560 MB.
    2. **Native allocator retention.** glibc held 778 MB in 58 per-thread arenas, of which 722 MB
       was free. The large native allocations came almost all from libSkiaSharp: 4.2 GB in 727
       allocations during the archive scan, against 0.9 GB in 403 for the control. This is the
       server's image code (trickplay tiles, screen grabs) running for archive items. Trickplay off
       cut arena memory by about 220 MB.
  - With every mirrored feature off, the peak was still about 950 MB. A GC collection mode that
    returns memory to the system (Aggressive) was tried: no lower peak; reverted.
  - **Not solved.** T13's memory criterion stays failing, and the report says so.

## 2026-12-07 Runs 6 and 7
- Run 6: 17 pass / 6 fail. Run 7: **20 pass / 4 fail** (T6, T20, T11, T13). T4-untouched,
  R5.7-listener, R5.7-listener-lifecycle and R5.4-artwork pass. T9 passes in the full suite.
- Plugin bugs found by run 6: the resolver and the listener cached the library folders for 10 s, so
  a library added just before its first scan was skipped (artwork test, listener test). Now any
  unknown path reloads them.
- T6/T20 leftovers in run 7, sorted by cause (each path checked against the database):
  - **The plugin's:** its settings XML (the server keeps a plugin's settings file on uninstall);
    item and two-letter metadata folders that the start-up artwork clean-up emptied but did not
    remove; two-letter trickplay and metadata folders that the server leaves above deleted items.
    All three are fixed: uninstall deletes the settings file, the artwork clean-up removes the
    folders it empties, and item removal removes emptied prefix folders.
  - **The harness's:** it added the three archive libraries after the "before install" snapshot.
    The server then created collection folders, metadata and trickplay for the loose real files in
    them, plugin or not. The spec's T6 sequence is snapshot, then install, then scan; adding
    libraries is not part of installing. The libraries are now added and scanned (and trickplay
    finished) before the snapshot. Nothing the plugin writes is excluded by this: the server
    ignores archives without the plugin, so every archive item, its metadata and trickplay still
    appear only after install.
  - Also: the snapshot is taken with the server stopped, so the comparison stops the server too
    (SQLite -shm/-wal exist only while it runs). The lifecycle's upgrade step left only the upgrade
    version in dist/, so T11/T13 could not install (404); the base version is packaged again first.
- **T11 in run 7** failed at +14.3%. Raw samples: without 14.14 / 16.18 s, with 16.16 / 16.16 s.
  T11 run alone twice on the next build: +0.0% and −0.1% (all eight samples 16.16–16.19 s). The
  failure is one fast baseline sample picked by best-of-2. The test's method was left unchanged;
  run 8 decides, and the report gives the samples.

## 2026-12-07 Run 8 stopped; fixtures re-recorded once more
- Run 8 (same code as run 7 plus the clean-uninstall fixes): every row up to T10 passed, including
  T4-untouched. T6 and T20 were down to 14 differences, and the log showed two real plugin bugs:
  1. After uninstall, shutdown ran the item removal a second time. The plugin was already gone,
     so this logged an error ("plugin instance is not loaded"). Now uninstall sets a flag and
     shutdown skips the second pass.
  2. Collages of libraries that hold only archives (and of the library roots) stayed after
     uninstall. The server draws them once a library has children with images. Now item removal
     deletes the library collages drawn since the plugin's first start (FirstStartedUtc, a new
     settings field). The server's post-scan task draws them again from whatever real children
     remain.
- **My mistake:** I built the fix while run 8 was in T11, against the one-heavy-job rule. That
  disturbed T11's timing, and T13 would have packaged code built mid-run. I stopped run 8, so its
  T11/T13 have no result. Stopping it skipped the suite's `finally` that restores fixture
  permissions. treeguard then failed on all 574 entries, every one for **mode and ctime only**.
  `set_fixture_permissions(False)` restored the modes; ctime alone remained. The suite's own
  `verify_canonical_except_ctime()` proved content, size, mode, owner and mtime equal and
  re-recorded the snapshots. treeguard verify: OK on plain (23), archived (524) and edge (27).
  Run 9 starts clean from this state; its first test (T4-untouched) re-checks strictly with ctime.

## 2026-12-07 Run 9; the lifecycle's "before" state settled
- Run 9 (one build, nothing else running): **Basic 20 pass / 4 fail / 0 not run** (T6, T20, T11,
  T13); Full 0 / 0 / 20 not run. T4 passed in both configurations, as did T4-untouched (strict,
  ctime). T6/T20 were down to 6 added paths with no log errors: the posters of the two library
  roots ("Media Folders" e9d5075a…, root f27caa37…).
- Proof that these are not the plugin's: on a fresh server with **no plugin**, set up exactly as
  the lifecycle's "before" state and snapshotted, one more scan added exactly those 6 paths
  (same item ids). The server's FolderImageProvider gives a root the poster of the first item that
  has one, and only when the root is refreshed at a scan. In the single scan before the snapshot,
  no item had an image yet. The lifecycle now scans a second time before the snapshot. Nothing the
  plugin writes is hidden by this, because the paths appear without the plugin.
  (Script: scratchpad rootproof.py; output in this entry.)
- The lifecycle alone, after that change: T5, T6, T10, T20 and R5.7-listener-lifecycle all
  **PASS** ("added paths none", log errors 0). Run 10 is the official full run.
- T11 failed in run 9 exactly as in run 7. Samples: without 14.15 / 16.18 s, with 16.17 / 16.16 s.
  In each full run, the first scan (without the plugin, right after the lifecycle) is 2 s faster;
  every other sample in both runs, and all eight in the solo runs, is 16.16-16.19 s. The method
  is unchanged (SPEC_QUESTIONS 6).

## 2026-12-07 Run 10 (official) and Stage D
- Run 10: Basic 22 pass / 2 fail (T11, T13) / 0 not run, i.e. spec T1-T20 18 / 2 / 0 plus the
  4 extra checks; Full 20 not run. T6 and T20 pass in the full suite. treeguard verify is
  OK afterwards.
- Run 10's first attempt could not package: api.nuget.org was unreachable for about 15 minutes
  (NU1900 as an error; BLOCKED_HOSTS). I stopped that attempt, which again left the fixtures
  read-only (mode and ctime only). They were restored and re-recorded after the proof, and the
  suite now runs its clean-up on SIGTERM/SIGHUP.
- Benchmarks: three runs per archive, median reported. An old-versus-new build check showed the
  slow single runs are machine noise, not a regression.
- REPORT.md rewritten; the test server is left on :8096 (/var/tmp/acc/main).

## 2026-12-07 Decisions (round 3)
- **Q5 → option (a), now in R5.7.** On Linux the listener serves only the Jellyfin process and its
  ffmpeg/ffprobe children. The peer is found through /proc; the token is a second factor. If the
  peer cannot be found, the token alone decides and one warning is logged. Other platforms use
  the token alone. The user guide must say that the server's logs contain the token and are
  private.
- **Q6 → the T11 method is in the spec:** one warm-up scan discarded, five alternating pairs,
  medians compared, all samples reported.
- **T13:** the plain control must have the same shape. For the memory gap, try in order and
  measure after each: (1) the plugin's own image work for archive items, one item at a time;
  (2) `malloc_trim` on Linux glibc after bursts of work, isolated (R7.5) and a no-op elsewhere.
  Trickplay stays on by default. `MALLOC_ARENA_MAX` may appear only as an optional tip in the
  guide. If T13 still fails, report the numbers; the test is not loosened.
- The T6, T15 and T17 interpretations are accepted. Slow formats (large tar.bz2, tar.xz, 7z)
  are accepted for now; the guide gives the measured numbers plainly.

## 2026-12-07 Full mode made real (stage 2 of round 3)
- Full mode had never worked: it loaded `libfuse.so.3` (the old libfuse 2 soname is `libfuse.so.2`;
  libfuse 3 ships `libfuse3.so.3`). Fixed, with the multi-threaded loop (`fuse_loop_mt_31`) and
  file handles in `fh`.
- **In place where possible.** fusermount3 needs write access to the mount point, so a library
  folder on read-only media cannot get a view in place. There the plugin mounts a separate view
  under its data folder and the settings page names the one-time step: point the library at that
  path. This is the "exact one-time step" R7.3 allows. Consequence: undoing it on uninstall is a
  manual step too (reported; SPEC_QUESTIONS 7).
- **Crash guard.** libfuse 3.14's `auto_unmount` does not work without `allow_other`: fusermount3
  tests the dead mount as root, gets EACCES and leaves it (fixed upstream later). Since
  `allow_other` needs `user_allow_other` in /etc/fuse.conf (root), each view instead gets a small
  `/bin/sh` watchdog that runs `fusermount3 -u -z` when Jellyfin's pid disappears. Measured:
  after `kill -9`, no mounts within 4 s.
- **Change forwarding.** A view hides inotify events for the real folder, so the plugin watches
  the real folder (through an O_PATH descriptor taken before mounting) and reports changes to
  `ILibraryMonitor.ReportFileSystemChanged`, only for libraries with real-time monitoring on.
- **Views up before the first scan:** the plugin reconciles at start-up, on `TaskExecuting` for
  the scan task, when a library changes, and every 30 s (that also removes views on disable).
- **FUSE becomes unusable after Full was chosen:** the mode stays Full (R7.2). Nothing is
  mounted, and the error is shown on the settings page and logged.
- **Views down, measured:** with FUSE made unavailable, one scan removed the archive items. With
  the views back, one scan restored them with the same item ids, played state, resume position
  and favourite: the server keeps user data by key. A view that dies mid-run (ENOTCONN) gives an
  IOException while listing, and the server then removes nothing (Folder.ValidateChildrenInternal2).
  No public API can stop a scan from removing what it cannot see, and nothing is lost, so the
  plugin does not try. The suite's `view-down` row measures this every run, playlists included.
- **How the suite tests Full mode.** The full battery, lifecycle, T11 and T13 run with writable
  media (the view in place, R7.3's default case). T2/T3 also run with read-only media, where the
  harness does the one-time step itself. The harness reaches the real files under an
  in-place view through a non-recursive bind mount of / (`/mnt/realroot`, test set-up only, as a
  Docker host path would). Basic mode is tested on a host without FUSE: fusermount3 is moved aside
  (libfuse runs it by its built-in path, so changing PATH alone would not do).

## 2026-12-07 R5.7 peer check, and how the suite still tests the listener
- Per request, in this order: method, then token, then peer (once per connection, cached), then
  archive. The client socket is found by its two ports in `/proc/self/net/tcp` **and `tcp6`**.
  .NET's HttpClient (the server's own stream relay) uses dual-mode sockets that show there as
  ::ffff:127.0.0.1; the first version missed this, and the real-socket unit test caught it. Allowed
  peers are the server itself and its direct children whose executable is the configured ffmpeg
  or ffprobe (the configured path, or its resolved link). A socket owned by another uid is refused
  at once.
- The acceptance harness is not Jellyfin's child, so with the right token it now gets 403 (checked).
  To keep checking the other listener conditions from outside (HEAD, ranges, archives
  outside the library folders), the server is restarted with the environment variable
  `ARCHIVEFOLDERS_TEST_PEER_PID` set to the suite's pid. It adds one allowed process. Only whoever
  starts the server can set it, and that person can already read the token in the config file.
- Not covered by an acceptance test: the "peer cannot be determined → token alone, one warning"
  branch. The unit test covers the verdict (Unknown); the single warning is code-reviewed only.

## 2026-12-07 T13 memory measures
- (1) `ImageWorkGate`: screen grabs, embedded images, audio covers and trickplay for archive items
  run one item at a time. Trickplay was already one width at a time; now a whole item holds the gate.
- (2) `MemoryReturn`: glibc `malloc_trim(0)` when the gate empties (end of a burst) and when a library
  scan ends. At most once per 10 s, off the caller's thread, Basic mode only. It is an isolated
  feature ("Memory return after bursts", R7.5) with its own T17 row. On musl it is missing and
  switches itself off with one warning; on Windows and macOS it does nothing.

## 2026-12-07 Full mode: scans are cancelled while a library view is down (supersedes "does not try")
- The suite's view-down row found a real loss. With no view at all, a scan removes the archive
  items. When they come back, ids, dates added, played state, resume position and favourites
  return, but **playlist entries do not**.
- Prevention through a public API: `TaskExecuting` fires after the scan task's cancellation token
  exists, and `ITaskManager.Cancel(worker)` is public. When a library folder's view is down (FUSE
  unusable, or a mount failed), the plugin cancels the library scan and logs an error that says
  why and how to proceed (fix FUSE or force Basic mode). A separate view that no library points at
  yet does not count.
- Cost: while FUSE is broken in Full mode, no library scan runs, not even for libraries without
  archives. This is the conservative reading: a scan that cannot see the archives would delete
  user data. Not covered: real-time monitor refreshes of single folders while a view is down
  (rare: the events come from the real folder only when files change).
- A view that dies while mounted (ENOTCONN, e.g. FUSE removed under a running server, so the
  shutdown cannot unmount) keeps everything: listing fails and the server removes nothing.
- Further plugin bugs found by the Full-mode runs, all fixed: .NET `File.Exists` is true for a
  dangling symlink, so a dangling `fusermount` link counted as FUSE; turning "force Basic" off left
  the stored reason "forced", so the mode was not sticky; overlapping reconciles (library events,
  scan task, timer) could mount a folder twice, so reconciles are now serialized; separate views
  are now `<hash>/<folder name>`, because the server shows a location under its folder name.

## 2026-12-07 (evening): xz read its input one byte per file read

Run 11 missed T3 on tar-xz (start max 3.08-3.29 s) in both modes. Probe bench on the fixture
itself (no server): Test Show E02 first byte 5.59 s, back to 25% 2.61 s, while `xz -dc` decodes
the whole archive in 0.28 s. Cause: SharpCompress's LZMA range decoder pulls input one byte at a
time, and the xz (and zstd) paths handed it the bare archive stream, so each byte was a separate
file read. The 7z path already had a 1 MB `BufferedStream`. Fix: a 64 KiB `BufferedStream` for xz
and zstd, counted in the session's memory reservation. After: first byte 0.84 s, back to 25% 0.33 s
(Big Buck: 2.75 s -> 0.47 s). zstd and compressed RAR were unaffected (bulk reads) and unchanged.
Raw runs: docs/bench/2026-12-07-xz-buffer.txt. The large-file benchmark in BENCHMARKS.md hid this
because its noise video is nearly incompressible (LZMA2 stores those chunks raw); it has to be
measured again. This is a bug fix, not a cache: the buffer holds compressed bytes and lives only
as long as one decoder session.

## 2026-12-07 (evening): T17 restore compared while screen grabs were still queued

Run 11 Basic T17 failed only in its last step: after all features were on again, six items had
no Primary image at compare time. The suite's `wait_idle` counted the server idle after 6 s with
no ffmpeg/ffprobe running and no RefreshLibrary task, but the plugin's image work (one item at a
time since the T13 measure) waits in a queue between ffmpeg runs, invisible to that check. The
plugin status now reports `ImageWorkPending`, and `wait_idle` also waits for it to be 0 (it logs
how long it waited). The comparison itself is unchanged; the suite only waits for the server's
own queued work to finish, the same way it already waits for scans. Trial 14 (Basic, t1+t17, 4
variants, new build): image work held the server 8-17 s at each of 10 settle points; T17 and
T17-restore PASS; T3-writable PASS with tar-xz in targets. Users see the same thing: screen grabs
for archive items appear a few seconds after the scan reports done.

## 2026-12-07 (late): T13 measured before and after each memory measure

Same suite T13 (Basic, all variants, same-shape plain control) three times on one build base
(docs/bench/2026-12-07-t13-measures.txt):

| Run | Peak, plugin | Peak, control | Excess (limit +256 MB) |
|---|---|---|---|
| (a) neither measure | 1138 MB | 705 MB | +433 MB |
| (b) image work one item at a time | 1042 MB | 636 MB | +406 MB |
| (c) and `malloc_trim` after bursts | 1024 MB | 659 MB | +365 MB |

Each measure helps a little (about 27 and 41 MB of excess) but the control alone moves 70 MB
between runs, so neither effect is clearly above the noise, and T13 still fails by about 110 MB.
Both stay in (small, measured, no visible cost except screen grabs for archive
items arriving a few seconds later). Trickplay stays on by default. `MALLOC_ARENA_MAX` stays an
optional tip in the user guide. In these three runs T13 also listed "extracted media copies":
those were two fixture episodes I had copied by hand into my scratch folder under /tmp for a 7z
experiment while the runs were going. They were not made by the plugin; I deleted them and
checked /tmp and /var/tmp for other media files outside the fixtures (none). Run 11 found none.

## 2026-12-07 (late): Stage 4.1, faster bzip2 decoder

Changes: Huffman symbols decoded by one 10-bit table lookup (slow path only for longer codes),
the bit reader refills to 48+ bits at a time, the 3.6 MB permutation array is kept for the
session instead of allocated per block (it was 3.6 MB of garbage per 900 kB block), the MTF
update is a memmove, and the output loop checks capacity only when the buffer is full. The
session's memory reservation now counts the permutation array honestly (900 000 x 6 bytes + 256 KiB;
before it under-counted by about 0.65 MB). Measured on the 387 MB bench video in tar.bz2, three
cold runs each (docs/bench/2026-12-07-stage4-*.jsonl): first byte (whole-file listing) 54.8-63.0 s
-> 24.9-25.6 s; seeks 120-180 ms instead of 250-390 ms; all reads byte-equal. For comparison,
`bzip2 -dc` on the same file takes 30.5 s, so the decoder is now faster than the reference
tool; the 3 s start target is still missed because listing a tar.bz2 means decoding the whole
file and bzip2 itself decodes at about 15 MB/s on video. Going further would mean decoding
blocks on several cores at once (more CPU and memory per stream); not done.

## 2026-12-07 (late): Stage 4.2 xz block seek points, 4.3 LZMA2 chunk seek points

- **xz blocks** (`XzIndex`, `XzBlockCodec`): a single-stream xz file with more than one block
  (xz -T, pixz, pxz) is read from its index (no decoding); a session starts at the block holding
  the target, decoded by the server's SharpCompress `XZBlock` (public type). One-block files and
  anything that is not one plain stream decode from the start as before. The uncompressed size is
  now taken only from a verified single-stream index (before, a concatenated file would have
  reported only its last stream's size).
- **LZMA2 chunks in 7z** (`Lzma2ChunkCodec`): the chunk headers give packed and unpacked sizes,
  so the list is walked without decoding, lazily and only as far as a read needs; every chunk
  that resets the dictionary (control 1 or 0xE0-0xFF) is a point (16 bytes each, nothing decoded
  is kept, so no cache in the R5.4 sense). 7-Zip writes one at every block boundary when it
  compresses with several threads: 4 x dictionary, 128 MB for the bench file (-mx=5, 32 MB
  dictionary), resets at 0, 128 and 256 MB.

Measured on the 387 MB bench video, three cold runs (docs/bench/2026-12-07-stage4-*.jsonl):

| | First byte | Jump to 50% | Back to 25% | Jump to 90% | Back to 10% |
|---|---|---|---|---|---|
| tar.xz (16 blocks) before | 9.9-19.4 s | 3.6 s | 1.9 s | 4.6 s | 0.60 s |
| tar.xz after | 0.20 s | 0.09 s | 0.14 s | 0.15 s | 0.08 s |
| 7z LZMA2 before | 0.10 s | 8.5 s | 4.0 s | 7.1 s | 1.3 s |
| 7z LZMA2 after | 0.10 s | 2.6 s | 4.0 s | 3.6 s | 1.3 s |

tar.xz now meets the T3 targets when it has blocks; a one-block xz (single-threaded xz, the
default of xz 5.4 here) is unchanged (first byte about 6.5-10 s on this file). 7z improves only
where a reset lies between the start and the target: going back to 25% (92 MB) still decodes
from 0 (4.0 s, target 2 s). New fixture variants tar-xz-mt and 7z-lzma2-mt cover both paths in
the acceptance suite; unit tests SeekPointTests cover both and the fallbacks.

## 2026-12-07 (late): two fixture variants, fixtures regenerated

`tar-xz-mt` (xz -T2 --block-size=1MiB: several xz blocks, as xz -T, pixz and pxz write) and
`7z-lzma2-mt` (7z -m0=lzma2:c=1m -mmt=2: a dictionary reset every 1 MB, as multi-threaded 7-Zip
writes) exercise the Stage 4 seek points end to end. `scripts/make-fixtures.sh` always rebuilds
everything, so all fixtures were regenerated (34 variants, nothing skipped) and the canonical
snapshots re-recorded by the script; treeguard verify OK on all three trees (23/544/27 entries)
before and after the unit tests (123 pass, including the two variants).

## 2026-12-08 - Run 12 findings: artwork copy race, NuGet audit in re-packaging
- Official run 12 (docs/acceptance-run12/): Full 24 pass / 3 fail (T6, T13, T20); Basic 16 pass / 9 fail. Two of the Basic failures were new:
  - T2 (and T2-writable, T17's "all on again restores T2"): every 7z variant lost its artwork. Plugin log: "Local artwork failed and is off ... IOException: The process cannot access the file '.../archive-artwork/<hash>.jpg.partial' because it is being used by another process". The server refreshed one item on two threads at once; both copies wrote the same `.partial` file, the second failed, and FeatureGuard turned the feature off for the rest of the scan (7z variants are scanned last). Reproduced with `ACC_MODES=Basic ACC_ONLY="t1 t2" ACC_CONFIGS=read-only` (T2 FAIL, 47 libraries), then fixed: copies are serialised per destination (64 striped locks) and the second writer finds the copy already current. Same trial after the fix: T2 PASS, 34 variants, no feature switched off. ArchiveNfo already uses a unique temp folder per copy.
  - T5, T11, T13 crashed in packaging with NU1900 (vulnerability data could not be fetched from api.nuget.org; it answered again minutes later), which also stopped the suite before T6, T10 and T20. The suite's repeated re-packaging now passes NUGET_AUDIT=false to scripts/package.sh; T1's build still runs the audit, so the check is not lost, only not repeated for the same packages.

## 2026-12-08 - Run 13 Basic T17: the suite compared while item refreshes were still running
- Run 13 (docs/acceptance-run13/): Basic 24/2/0 (T13, T17), Full 24/3/0 (T6, T13, T20). The artwork race fix held (Basic T2 PASS).
- Basic T17 failed at "all on again restores T2": screen grabs missing for one film and one episode per variant. A first T17-only trial gave a different picture (restore PASS, but a "spread" where the *plain* library still had ProductionYear None), so the suite was comparing while the server was still working. `wait_idle` watched ffmpeg, the scan task and the plugin's image queue, but not the server's item-refresh queue, where `/Items/{id}/Refresh` work runs (ProviderManager; not a scheduled task).
- The plugin's status now reports `ServerRefreshes`: IProviderManager.GetRefreshQueue() (waiting) plus refreshes in progress, counted from the server's RefreshStarted/RefreshCompleted events (Folder.ValidateChildrenInternal raises them in try/finally). Read-only; it changes nothing the server does. wait_idle also waits for it to reach 0. Trial after: T17-restore PASS ("server item refreshes kept it busy for 17 s").
- Still seen in both T17 trials, not in run 13: during the "Episode numbers" iteration, Music 7z-store's artist has RunTimeTicks 0 (plain 400000000). Episode numbers touches only episodes. The artist's runtime is the sum of its songs' at the moment the artist refreshes (MetadataService.UpdateCumulativeRunTimeTicks); the previous iteration (music artist/album folders failing) had turned those folders into plain folders, and on recovery the artist refreshed before its songs in 7z-store were probed. That is the previous feature's recovery needing a second pass, seen in the next iteration. The test is not changed; if it shows in the official run it is reported as a T17 failure with this explanation.

## 2026-12-08 - T13 with MALLOC_ARENA_MAX=2 (the optional tip, measured)
- `MALLOC_ARENA_MAX=2 ACC_MODES=Basic ACC_ONLY="t1 t13" scripts/acceptance/run.sh`; the suite's servers inherit the environment (checked in /proc/<pid>/environ of the running server: MALLOC_ARENA_MAX=2). Raw line: docs/bench/2026-12-08-t13-malloc-arena-max-2.txt.
- Plugin server: peak 1265 MB (run 13 without: 1195 MB), RSS at the end 650 MB (877 MB). Plain control of the same shape: peak 529 MB (692 MB), end 422 MB (616 MB). T13 still fails (+736 MB against +256).
- So the tip does not lower the plugin server's peak; it lowers what is held after the work by ~230 MB, and helps the plain control's peak more than the archive run's. One sample each, compared across runs on a noisy machine. The user guide gives these numbers; the tip stays optional.

## 2026-12-08 - Run 14; T11 timed both arms alike again
- Run 14 (docs/acceptance-run14/): Basic 24/2/0 (T13, T17), Full 23/4/0 (T6, T11, T13, T20).
- Full T11 failed at +14.6%: samples without [16.3, 14.24, 16.42, 14.24, 14.22], with [16.28, 16.35, 16.34, 16.3, 16.32]. It passed in runs 12 and 13 (+0.1 to +0.3%) under the same method. Cause found in the harness, not the plugin: T11 times a scan up to `wait_idle`, and since 2026-12-07/08 `wait_idle` also polls two signals only the plugin reports (image work, and since 5975aae the server's item refreshes). Without the plugin those calls return 404 and count as idle; with it the "with" arm waits on more than the "without" arm does. The two arms must end on the same test, so T11 now calls `wait_idle(..., plugin_signals=False)`: ffmpeg/ffprobe and the scan task only, as before those signals existed. The method (warm-up, five alternating pairs, medians) and the 10% limit are unchanged. This change was made after the failure; the reason is that the bias was introduced by my own harness change, and it is reported here and in REPORT.md.
- The suite now copies each test server's log into artifacts/acceptance/server-logs/ before wiping the server (the Full half reused the Basic main server's folder, so Basic logs were lost twice).
- Basic-only diagnostic run (all tests, logs kept): T11 still bimodal with identical end-of-scan signals (without [14.23, 16.33, 16.28, 14.19, 14.35], with all ~16.2). The server logs show why: the scan itself took 12.0-12.2 s without and ~12.9 s with the plugin; the rest of each sample is the harness's tail (2.3 to 4.2 s from "Scan Media Library Completed" to the server being stopped), set by `wait_idle` polling in ~1 s steps until three quiet polls. That quantisation alone moves a sample by ~2 s (~14%), more than the 10% the test must resolve. T11 now takes each sample from the server's own record of the scan (RefreshLibrary LastExecutionResult, StartTimeUtc to EndTimeUtc) and still reports the wall-clock samples. Method (warm-up, five alternating pairs, medians, 10%) unchanged. Trial: +0.7% (without [12.87, 12.58, 12.77, 12.19, 12.67], with [12.27, 12.76, 15.95, 12.75, 12.98]); **that trial overlapped a plugin build I started by mistake (~09:58), breaking the one-heavy-job rule**, so it counts for nothing; the official run decides.
- Basic T17-restore failed in run 14 and in this diagnostic run exactly as in run 13: screen grabs (Primary) missing on Sintel and S01E01 in zip-store, tar and 7z-store, which are the two items whose Primary comes from a screen grab. Both had trickplay made during the restore, so the refresh reached them. T17-only trials pass; the full run's main server also holds the T15 libraries and has run T2-T15 before. The plugin did not log why the screen grabber returned nothing; it now logs (Information) each case where it returns no screen grab: feature off, no default video stream known yet, no video stream in the media info, or cancelled by the server.

## 2026-12-08 - T17-restore cause found: one non-video file switched screen grabs off server-wide
- Basic-only diagnostic run with the new log lines (Basic 22/2/0: T13, T17; T11 PASS at +3.9% on the server-recorded scan time, without [12.18, 12.05, 12.3, 12.3, 12.17], with [12.55, 12.65, 12.79, 12.3, 12.91]).
- The main server's log has "Embedded images and screen grabs failed and is off ... FfmpegException: ffmpeg image extraction failed for .../7Zip.solid.Deflate/3.bin" in every T17 iteration, including the final one with nothing forced (11:03:29, after the last restart). The T15 libraries hold SharpCompress's test archives, whose entries are not media; the server lists one as a film and asks for a screen grab; ffmpeg fails on that one file and FeatureGuard treats it as the feature being broken for this Jellyfin version, so every later screen grab on that server (Sintel, S01E01) returns nothing. T17-only trials passed because they have no T15 libraries.
- That is a plugin bug, not a test problem: on a user's server one damaged or non-video file in any archive would turn screen grabs off until a restart. FeatureGuard is meant for server interface breakage (R7.5). Fix: an ffmpeg failure on a file (FfmpegException) now gives that item no image and a warning, as the server's own providers do, and the feature stays on. The same applies to embedded images, audio cover art and trickplay (same pattern). Anything else (a missing member, a changed interface) still switches the feature off.
- Trial after the fix (`ACC_MODES=Basic ACC_CONFIGS=read-only ACC_ONLY="t15 t17"`, so the T15 libraries share the server as in a full run): T15 PASS, T17 PASS, T17-restore PASS ("all equal"). The log shows ten "no image for "3": ffmpeg image extraction failed" warnings and one Images switch-off, the forced one (TestFailFeatures). Treeguard OK on all three trees.

## 2026-12-08 - Run 15 (official) and Stage 5
- Run 15 (docs/acceptance-run15/): Basic 25/1/0 (T13), Full 24/3/0 (T6, T13, T20). T17 passes in Basic for the first time since run 12. T11 on server-recorded scan time: Basic +4.6%, Full +7.4% (wall-clock samples all 16.2-16.3 s in both arms this run). T13 excess: Basic +684 MB (highest so far, not explained), Full +477 MB. Treeguard verify OK after the run.
- Left on :8096: the Full-mode main server (mode is per server; one server cannot show both sets).

## 2026-12-08 - Decisions (round 4)
- **Question 7 (in-place views):** not acceptable as a default; covering a library folder locks everything else out. Separate views are the default; in place becomes an advanced opt-in, off by default (R7.3).
- **No manual step:** the plugin may repoint a library to its view through the public API when the administrator turns Full mode on, and repoints back when Full mode is turned off, on uninstall and on disable.
- **Out of the box the plugin is in Basic mode** and changes no setting. Full mode is offered when FUSE is present and turned on by the administrator (R7.1). This replaces "Full automatically when FUSE is present".
- **View paths never move in normal operation** (restart, reboot, upgrade, port change). No relocation feature: a moved real folder is a new folder and a rescan, as without the plugin.
- **Views take no disk space:** to be proved.
- **T6 and T20 in Full mode:** finding accepted; the empty bucket folders are the server's own behaviour and the tests now ignore them (spec note under the tests). The measurement that shows it is kept.
- **T11:** timing the server's own scan record is accepted; keep reporting both kinds of sample.
- **T13 memory:** stays a reported failure for now; Stage 3 measures how it scales.
- **Licence:** GPLv3 for the whole repository, one licence.

## 2026-12-08 - Stage 2 trial findings
- Uninstall in Full mode: libraries are now switched back to their real folders *before* the uninstall clean-up (new `Plugin.LeavingFullMode` event, raised before `Uninstalling`). Before, the clean-up ran first and the switch-back's revalidation re-made three library collage posters that nothing removed (T6 Full, trial 2026-12-08 20:28).
- Trickplay work queued for an item that is gone by its turn (a library switched to Full mode) is skipped instead of running against a removed item.
- Deleted by hand in Full mode stays a reported failure (SPEC_QUESTIONS 8): the libraries keep pointing at the view paths (links to the real folders), so plain items carry new ids and the server drops the trickplay folders of the old ids; the trial lists those as REMOVED paths in T6/T20. Not hidden or ignored.
- Run 16, Basic T13: the "extracted media copies" criterion flagged 5 files, all under `/var/tmp/measure`. That is my own Stage 3 measurement data (hard links and a copy of a fixture film), left on disk when the official run started. It is my mistake, not plugin output. I deleted the folder at 22:59, before Full mode's T13 ran. T13 Basic fails on memory regardless (1459 vs 704 MB, +755 MB, allowed +256). The row stays as recorded. A separate Basic T13 trial after the run shows the copies criterion without the contamination.
- Run 16, Full T4-untouched: FAIL, 0 items read ("no plain counterpart"). The harness mapped an item to its plain file only by an `archived/` path, or else through a plain library on the same server. In Full mode with separate views, item paths are below the view, and the T4-untouched server has no plain library. The fixtures verified unchanged (strict, ctime included). Fix in `checks.py`: a view path is translated to its real folder through the plugin's status (`Views`: MountPoint and Source) before the mapping. The test itself is unchanged. Because of this and the T13 contamination above, a clean official run 17 follows run 16.
- Run 16, Full T15: FAIL on 4 log lines. They are 2 ordinary `.bin` files at the top of the SharpCompress test folder (`adc_compressed.bin`, `adc_decompressed.bin`, not archives), each probed twice, read through the view. T15's own rule leaves errors on ordinary files to the server, but recognised them only by the real path. Same harness gap as T4-untouched. Fix: T15 translates the error's path from the view to the real folder before applying its two rules (control twin, ordinary file). Errors on items inside archives are still counted. Checked offline against run 16's log: 0 left in T15's window.

## 2026-12-09 - Decisions (round 5)
- **Question 8:** the conservative reading is confirmed: no loss wins, the link at V and the library pointing at it stay when the plugin is deleted by hand (R5.3). T6 and T20 in Full mode are to accept them.
- **T13 memory:** accepted as a documented figure, no longer pass or fail; measured and reported the same way.
- Until SPEC.md carries both, the official rows are graded against the file as it stands and the report gives both readings.
- Review findings 1-4 and items 5-8 of round 5 are worked through below; each finding is first confirmed by a test that fails before the fix.

## 2026-12-09 - Finding 1 (writable archive-owned files) and finding 2 (links): ADR 0005
- Finding 1 confirmed by a mounted test before the fix (`docs/review5/finding1-before.txt`): `open(O_WRONLY)` on an archive ignored for a name collision and on `.par2`/`.sfv`/`.rev` files succeeded through a view, and `File.WriteAllText` replaced their contents in the real folder. Fix: an open with write access or `O_TRUNC` now goes through `ForWrite` like every other change. After: 10/10 (`finding1-after.txt`).
- New test project `src/Jellyfin.Plugin.ArchiveFolders.Tests`: mounts the plugin's own `FuseMount` in the test process (needs fuse3; fails, not skipped, without it).
- Finding 2 confirmed (`finding2-before.txt`: 6 of 8 link tests failed). ADR 0005: links are shown as links, and their targets lead back into the view (inside X unchanged or mapped to V; outside X through the unlisted `.archivefolders-links` namespace). A link with an archive name is read as an archive piece. After: 8/8.
- The Core unit test `Links_AreNeverFollowedOrChanged` encoded the 0.1.0.0 rule that the finding reverses. It is replaced by `ALink_IsChangedItself_AndItsTargetLeadsBackIntoTheView`, which tests the new rule (unit level, no mount). The replacement is a change of design, not of an acceptance test.

## 2026-12-11 - SPEC.md changed after review round 5
- `docs/SPEC.md` changed: R2.2 (changes the server makes to ordinary files through a view are the server's), R5.3 (Full mode deleted by hand: links and libraries stay), R7.3 (server-only views in five points, opening for writing is a change, recovery files archive-owned only beside an archive, links, names differing only in case), T13 (memory a documented figure), new T22, the T6/T20 note.
- What this changes in work already committed:
  - **Item 1:** O_APPEND and O_CREAT are changes too (O_RDONLY|O_TRUNC already was); ftruncate on a handle of an archive-owned file is refused; `.par2/.rev/.sfv` are archive-owned only when their folder holds an archive, and `HoldsArchives` follows the same rule; ADR 0004 section 3 updated.
  - **Item 2:** R7.3 states the outcome; ADR 0005's mechanism is kept only if it meets it, including the folder link `ResolveReal` follows.
  - **Item 3:** commit 7d0ffdc does not meet the changed R7.3 and is reworked: it checked getattr, readlink and readdir (looking is now unrestricted), let pid 0 through, and wrote a notice file beside the views (dropped; the user guide says it instead). The check moves to open, create and the path-based changes only, with the five points of R7.3; the server's own threads are recognised without scanning /proc; the FUSE caller ids are first measured by experiment.
  - **Item 4:** both switches are removed outright (not compiled out); the suite uses a real child process as the listener peer and a server copy without the library for T8. No switch for T22.
  - **Item 9 (new):** names differing only in case.
  - **Item 6:** limit workers only where libfuse supports it, enough that a slow seek cannot stall a scan.

## 2026-12-11 - Item 3 reworked to the correction (ADR 0006)
- Experiment first (`scripts/experiments/fuse_caller.c`, `docs/review5/item3-fuse-caller.txt`): FUSE reports thread ids (ffmpeg's reads come from its demuxer thread); release always reports 0; flush comes from whichever process closes; a caller the daemon's pid namespace cannot see is 0 for open and read too. 7d0ffdc accepted 0 as "the kernel": a hole, now closed.
- The check now runs only in open, create and path-based changes; looking and handle operations are never checked. Server threads are recognised via `/proc/<server>/task/<id>` (no scan). 0 or an unreadable ancestry is refused. The notice file is dropped; the user guide carries the text, including that a view that is down is a plain link with no protection.
- Full mode is reported unavailable when the host cannot show the server's child processes (one `/bin/sh` child checked at start-up).

## 2026-12-11 - Item 9: names differing only in case
- Confirmed by `CaseTests` before the fix (`docs/review5/item9-before.txt`): `SplitSetDetector.Layout` threw "same key" for `Folder.jpg` beside `folder.jpg`, so the folder failed to list.
- Fix: exact names are keys; a pattern-built piece name (`.rar` head, `.zip` tail) still finds a piece that differs only in case; sets group by their exact base name, so `A.part1.rar` and `a.part1.rar` are two sets; two pieces with the same number keep the first, leaving the other an ordinary file. A3 collisions compare names as the filesystem does: exact on Linux (`Movie.zip` no longer loses to a folder `movie`), without case on Windows and macOS. After: 3/3, Core 155/155.

## 2026-12-11 - Item 6 (correction): worker cap raised so a slow seek cannot stall a scan
- New mounted test `SlowSeekTests`: cores+2 seeks to the end of large xz files at once while lookups, listings and small reads are timed. With 4 workers per view (the cap from 2026-12-09) the 5th and 6th seeks waited for a worker and a probe took 7.4 s (`docs/review5/item6-stall.txt`). With max(16, 2 x cores) the seeks overlap and the worst probe is 42 ms.
- Cap: max(16, 2 x cores), one idle worker kept; applied only where libfuse has `fuse_loop_cfg_set_max_threads` (3.12+); older libfuse keeps its default of 10. Thread counts for 1/10/40 views are measured again at this cap.

## 2026-12-11 - Item 7: deleting an archive item answers 500, as a stock server does for a read-only file
- Measured (`scripts/experiments/delete_readonly.py`, `docs/review5/item7-stock-delete.json`): a stock Jellyfin 12.4 with no plugin, asked to delete two films it cannot delete (folder 0555, file 0444), answers HTTP 500 and logs `[ERR] ExceptionMiddleware: Access to the path ... is denied`; the files stay. Run 17's Full mode archive delete (T21) gave the same status and the same log line, because the view refuses the change with "permission denied" (the kernel's own check on the 0555 archive folder).
- No public API lets a plugin refuse one item's deletion before the server tries it: `BaseItem.CanDelete` belongs to the built-in item types, and the only switches are user policies (`EnableContentDeletion`...), which R5.1 forbids changing. So nothing is changed in code; the user guide says deleting an item that comes from an archive fails with an error, as for any read-only file.
- Item 5: new suite row `R7.3-identity` (Full mode): played, play count, rating, like, favourite, position, chosen audio and subtitle stream, and collection membership of an ordinary and an archive film, before, after Full mode on, after it is off again.
- T17 no longer uses a setting inside the plugin (T22: no test-only switches). `TestFailFeatures` is removed; the harness injects the failures with a .NET startup hook in the test server only (`scripts/acceptance/faulthook`, Lib.Harmony 2.4.3, MIT, not packaged) that makes each feature's own methods throw a `MissingMethodException`, and checks that every target method was patched.

## 2026-12-11 - T17 harness: clean baseline per feature, settled reading
Basic trials showed two differences outside the failing feature, both in a reading taken while
the server was still settling: a 7z-store artist's run time 0 right after the music-folders
fault was lifted (the artist refreshed before its re-created tracks), and a *plain* film's year
missing mid-refresh (the plain library is never faulted). T17 now starts each feature from a
clean library (no fault, full refresh) and reads until two readings in a row agree. The
criterion is unchanged: any difference beyond the failing feature's own effect in the settled
state fails T17. NFO fault: patching one instantiation of the generic ApplyInternal<T> did not
take; the hook targets the non-generic CopyEntry/ClearOldMetadata on that path instead.

## 2026-12-11 - T13 memory no longer decides the verdict (suite caught up with the SPEC)
SPEC T13 (decision 2026-12-09, round 5): peak memory is measured against the plain
control and reported with its causes; it is not a pass/fail criterion. The suite still applied
the old "+256 MB" limit, which I missed when the SPEC changed: run 18 started with it and its
T13 rows say FAIL on memory alone. Fixed in the suite (memory must be measured; its size is
reported, with the breakdown, every time). Run 18 continues so the rest of it can be read; a
whole new run with the fixed suite is the official one if nothing else has to change.

## 2026-12-11 - T21 "changes in the view": judged after the kernel's 1 s cache, both readings kept
Run 19's T21 found a change made in X by another user not yet visible in the view at the very
moment the change finished (run 18 had seen it). SPEC T21 asks that the view and the library
"follow"; "at once" was the harness's own wording. The view sets no FUSE cache timeouts, so the
kernel keeps names and attributes it looked up for libfuse's default 1 s: a name the server
looked up just before the change can stay visible that long. T21 now records the reading right
away and the reading 1.1 s later, and judges the second. REPORT lists the up-to-1 s lag as a
difference from a plain folder. If the reading after 1.1 s ever fails, that is a real failure.

## 2026-12-17 - 0.1.1.0: media types tested, download tweak, mode for all libraries, logo
Tested in a fresh workspace with Jellyfin 12.4 and jellyfin-ffmpeg 8.1.3, both built from source
at the tags in ENVIRONMENT.md.
- Every library type was tested against plain twins with new fixtures (`scripts/extra-tests`,
  results in `docs/REPORT_0.1.1.md`). Basic mode gaps found and documented, not fixed: photo
  details, epub details, lyrics, extras/trailers/theme media, CD1/CD2 albums, music-video NFO
  album; in both modes several versions of one film are not grouped (Full mode: a database
  foreign-key error for the second version after the switch).
- With a distribution ffmpeg (no `-only_first_vframe`) the plugin's first-frame probe fails once
  and the feature guard switches "External subtitles and audio" off for every archive item; the
  server itself checks the option first. Documented; not fixed in 0.1.1.
- Download tweak (ADR 0007): opt-in MVC filter on the server's Download endpoint, off by
  default. The ADR gives the reading of R1.2 and the risks.
- Mode for all libraries (ADR 0008): the R7.1 "for all libraries" action was missing from the
  settings page; added as a three-way choice. Force Basic now also switches back partly
  switched libraries.
- Logo: original artwork `images/logo.svg`, rendered to `images/logo.png`, referenced by
  `imageUrl` in build.yaml and the repository manifest (the server downloads it on install).
- build.yaml: package owner set to the repository's account name (it was a placeholder).

## 2026-12-17 - Logo address and Jellyfin's catalogue refresh (suite run for 0.1.1, Basic T5 crash)
Basic T5 crashed in the lifecycle test: after Disable, restart, Enable, restart the plugin was
still Disabled. Cause, from the 12.4 source and a side test (`enable_race`, 2 tries each): every
catalogue refresh rewrites each installed plugin's meta.json (`InstallationManager` ->
`PluginManager.PopulateManifest`), with the status it read at the start, and first downloads
the plugin image if the plugin folder has none. The package's manifest pointed at the logo on
GitHub, which answers 404 until it is published; the slow failing download kept a refresh begun
while Disabled running past the Enable, and it wrote Disabled back. Logo address not answering:
Enable lost 1 of 2 times; logo served: kept 2 of 2. Not a plugin fault; it can hit any plugin
with an image on a server that cannot fetch it. Fix in the harness, not the test: package.sh's
local repository now serves the logo and its manifest points there (it already serves the
package). The published manifest points at GitHub, which works once the logo is pushed.
Changed between the suite's two modes: Full mode's run uses it; Basic's lifecycle test is rerun.

## 2026-12-17 - GitHub Actions that work for this repository
The first run of the template's workflows failed: they call Jellyfin's shared ones, which
expect build.yaml and a .sln at the repository root and cannot install
system packages; here build.yaml and the solution (.slnx) are under src/, and the unit tests
need generated fixtures (missing ones fail by design) and FUSE.
- Build: own workflow, same pinned actions; runs scripts/package.sh (the release packaging) with
  JPRM 1.1.0 and keeps the zip as an artifact.
- Test: own workflow; installs ffmpeg, fuse3, 7zip, rar, zstd, zip; generates the fixtures;
  fails if any variant other than rar-multivolume-old is skipped (Ubuntu's RAR 7 cannot write
  RAR4; the acceptance suite covers it); runs every unit test.
- CodeQL: the shared workflow, now pointed at this repository (it was set to the template's
  name, so it always skipped), with the permissions code scanning needs.
- Removed template workflows that do not apply: release drafts and bump PRs (releases here are
  made by hand), slash-command dispatch and rebase (its token was a placeholder), label sync.
Rehearsed in the workspace as a non-root user with /dev/fuse open to all, as on GitHub's
runners: 155/155 and 28/28 unit tests pass, and the build gives the same four-file zip.

## 2026-12-24 - 0.1.2.0: names in item paths
Basic mode's item paths are URLs, and the server puts any path that is not a file between double quotes in
the ffmpeg and ffprobe command lines without escaping it (`EncodingUtils.GetInputArgument`, 12.4). A
quote in an archive's or entry's name ended the argument there. Shown on a real server with 0.1.1.0: scanning
an archive called `Option (2002)" -o x.txt -user_agent "x.zip` made ffprobe write `x.txt` in the server's
working folder. `VirtualPaths.EscapeSegment` now encodes quotes, backslashes and control characters as well as
`%`, `#` and `?`; the listener decodes them. Full mode was never affected (its paths are files, which the
server does escape), nor were the plugin's own calls (argument lists).
- Item ids come from paths, so items with such a character get a new id. Nothing is lost by that: they could
  not be probed or played before. They are replaced once after the update (`PathFormat`), not at the
  next scan, so that no old path stays in use.
- The server also names items after their path, so `%`, `#` and `?` showed as escape codes in titles. Items now
  get the real name when they are added (`ItemNames`), before a metadata search uses it.
- A name such as `x\.zip` is not shown: the server's own ignore rules take it for a hidden file.

## 2026-12-24 - 0.1.2.0: a folder that is away
A drive or share that is not mounted looks like a missing or an empty folder. The server keeps the items of a
library folder in that state (`Folder.IsLibraryFolderAccessible`); the plugin now does too, in every place that
used to act on it:
- leaving Full mode (by hand, forced Basic mode, disable, uninstall): the view's path stays in the library with
  its items, and a link to the real folder stands there once the plugin is gone. Pointing the library at the
  real path anyway was the alternative; the server refuses a path that does not exist, and the items under the
  view would go before their successors exist, taking the watch state of films without online ids along;
- a scan in Basic mode: archive items of that folder are kept.
An empty folder counts as away only if the library has items from it.

## 2026-12-24 - 0.1.2.0: settings are checked where they are saved
`Plugin.UpdateConfiguration` is the one door for the settings page and the configuration API, so the rules are there
(`SettingsRules`). The server turns the refusal into a 400 without its text, hence `CheckSettings` for the page. The
plugin's own records in the settings (views, token, created folders) are taken from the settings in use, whatever
the caller sends: a page opened before a mode switch could otherwise save an old record.
A view is recognised by the record, or by the link at its path if the name in it matches the link's target;
never by its location alone. Port and token can change while the server runs, and because the address is part of
every item's path, the old items hand over their user data to the new ones (`IdentityCarry`, as between modes).

## 2026-12-24 - 0.1.2.0: library covers at uninstall
The server draws a cover for each library from its items and keeps it in its metadata folder; a cover someone uploads
goes into the library's own folder (`CollectionFolder.IsSaveLocalMetadataEnabled`, checked on a server), so the two
cannot be confused. Drawn covers are removed only for libraries that held archive items, and for the library roots.

## 2026-12-24 - 0.1.2.0: releases built from their tag, licences, CI
- Releases are built by `release.yaml` on GitHub from the commit they are tagged with. The same commit and .NET SDK
  give the same zip in any folder, cloned from the same address (checked with two clones): no machine paths in the
  DLLs, the commit's time in the zip. So a published hash can be checked by anyone, and the catalogue's checksum is known before the release: the
  workflow refuses to publish a package that does not match it.
- The catalogue (`manifest.json`) lists 0.1.2.0 only: the versions before it take options from archive names,
  so their packages are not offered.
- Parts of Basic mode adapted from the Jellyfin server are declared in NOTICE and in each file. The licence stays
  GPL-3.0-only without an added permission for SharpCompress's RAR code, because none of it is included here; README and
  NOTICE say where it comes from.
- `rar` is not used in CI any more (trial software); see DEPENDENCIES.
- CodeQL's steps are in the repository with pinned actions; Dependabot proposes new pins monthly.
- The name stays: it says what the plugin is for, follows the naming of Jellyfin's plugin template, and is part of the
  address servers poll for updates. README, NOTICE and the catalogue say the project is independent.

## 2026-12-24 - Harness: Enable waits for the server's own update check
The race of 2026-12-17 (a catalogue refresh writes each plugin's status back as it was at its start) also happens
with the logo served, when Enable follows a restart at once: the server checks for plugin updates right after start-up.
Basic T5 hit it once in this run; the plugin is not even loaded at that moment. The suite now waits for that check to
finish before it sends Enable (`wait_plugin_updates`), and the lifecycle test was run again.

## 2026-12-24 - Harness: T21 waits for the link after a crash
T21 kills the server and expects the link to the real folder at the view's path within 15 seconds.
It waited until the view was no longer mounted and then looked for the link once. The crash guard
unmounts first and makes the link 2 to 5 ms later, and one run looked in between (the server's log:
the next start came 7 s after the kill, so the wait had not run out). It now waits for the link
itself, with the same limit. `leaving.py crash` kills the server 20 times and measures: links back
every time, 1.2 to 3.1 s after the kill.

## 2026-12-25 - 0.1.2.0: crashes and power cuts
Tested so far: a server killed at rest. New: `power_cut.py` puts the server's folders on a disk image, shuts that file
system down without a flush (`EXT4_IOC_SHUTDOWN`, as xfstests does) at evenly spread moments of everything the plugin
does, kills every process, mounts the disk again and starts the server once. What it found, and what was done:
- **A switch that was cut off stayed half done:** a library with its real folder and its view, films listed twice. A
  switch is now noted in the settings before it begins and finished at the next start (`UnfinishedSwitches`); where FUSE
  is gone it is taken back. In place, where the old items go before the new ones exist, the user data waits in a file
  (`InPlaceJournal`).
- **A restart in the middle of a switch or a scan** took the views away while they were being read. Both end first now.
- **A view stayed on the empty mount point** when the drive was mounted after the server started. The view is made again
  when another folder stands at the path in two checks in a row (two, because some file systems give a folder a new
  inode number at each look).
- **Settings:** the server's own way of saving empties the file and writes it again. Now written beside and moved into
  place, flushed (`Durable.Replace`).
- **Order:** SQLite in the server's mode, and the server's library files, are flushed whenever the system likes. A note
  that something is done is written after `syncfs` on the server's folders, and a library loses a folder only after its
  replacement is on the disk.
- **A killed server that could not be started again:** ADR 0004 section 7.
- **Under load, in both modes** (`load-basic`, `load-full`): films playing and being converted, library scans, then a power
  cut, a kill or a restart. Nothing more was found there than the point above.
Found by the long runs that followed: the status request failed when an artwork folder disappeared while its size was
added up; and the background check of archive items refreshed items a switch had just removed, which the server's
database answered with errors. A switch holds that check off now (`ArchiveSync.WhileIdle`).
Not done: `fsync` for copied artwork (the server does not do it for its own images; a refresh makes it again).
