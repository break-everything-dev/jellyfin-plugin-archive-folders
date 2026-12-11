# Specification: archive support for Jellyfin, as a plugin

Owner's intent, in one line: **an archive in a library should simply be a
folder to the end user, and the server should be exactly as it was once the
plugin is removed.**

Why this exists: **to save disk space.** People keep media in archives so it
takes less room. A solution that needs extra disk space to play it defeats
the purpose. When a design choice trades disk space against anything else,
disk space wins.

This file is the contract. Claude Code must not edit it. Questions and proposed
changes go in `docs/SPEC_QUESTIONS.md`.

Words used below: MUST / MUST NOT are hard requirements. "The server" is the
Jellyfin server the plugin is installed on. "Library folder" is any folder a
Jellyfin library points at.

---

## 1. Hard requirements

### R1. It is a plugin, and only a plugin
- R1.1 Delivered as a standard Jellyfin plugin package that installs from a
  plugin repository (manifest URL) through Dashboard > Plugins, and uninstalls
  from the same screen.
- R1.2 MUST NOT patch, replace, fork or rebuild the server, its web client or
  its ffmpeg. MUST NOT replace or decorate core server services, use runtime
  code patching (Harmony or similar), or reach into private server internals
  by reflection. Only the public plugin surface is allowed.
- R1.3 MUST NOT require root, kernel modules, system services or any manual
  step on the server host. Installing the plugin is the only step. FUSE is
  the one optional dependency (section 1a): used when the host already has
  it, never installed or configured by the plugin, never needing root.
- R1.4 Basic mode (section 1a) MUST work on every platform Jellyfin supports
  (Linux, Windows, macOS, official Docker image) with nothing
  platform-specific. Full mode is Linux first. The sandbox tests Linux; code
  outside the Full-mode mount layer must avoid anything Linux-only.

### R2. Archives are never modified
- R2.1 An archive's bytes, name, location, permissions, ownership and
  timestamps MUST be identical before and after anything the plugin does.
- R2.2 The plugin MUST NOT, of its own accord, create, rename, move or delete
  anything inside a library folder. (Changes the server itself makes to
  ordinary files, passed through a Full-mode view, are the server's: R7.3.) No extracted files, no sidecars, no index files, no
  metadata, no temp files. Everything the plugin writes goes under the
  server's own cache/data directories (R5).
- R2.3 Archives MUST be opened read-only with shared-read access.
- R2.4 It MUST be impossible to delete or alter an archive through the plugin.
  Items that come from inside an archive MUST NOT be deletable from the
  Jellyfin UI or API (default; see A8).
- R2.5 The plugin MUST work when the library folder is mounted read-only.

### R3. Formats, compressed and uncompressed
- R3.1 Supported: ZIP (stored and deflate, including ZIP64), RAR (v4 and v5,
  stored and compressed, single and multi-volume), TAR, TAR+gzip (`.tar.gz`,
  `.tgz`), TAR+bzip2, TAR+xz, TAR+zstd, 7z (stored and LZMA), and single
  compressed files (`.gz`, `.bz2`, `.xz`, `.zst`).
- R3.7 **Split sets are one archive.** Every common way of cutting an archive
  into pieces MUST work: RAR volumes in both namings (`.part1.rar`,
  `.part2.rar`... and `.rar`, `.r00`, `.r01`...), split ZIP (`.z01`, `.z02`...
  `.zip`), 7z volumes (`.7z.001`...), and any supported archive or plain
  media file cut into numbered pieces (`.001`, `.002`...). The set appears
  once, as the folder (or file) it would be if joined. It is read across
  piece boundaries in place; pieces are never joined on disk. If a piece is
  missing or truncated the whole set is skipped with a warning that names
  the piece. Recovery and checksum files (`.par2`, `.rev`, `.sfv`) are
  ignored, never read as media and never written.
- R3.2 Both uncompressed ("stored") and compressed entries MUST play, seek and
  transcode correctly **without being extracted to disk**. Stored entries are
  read straight out of the archive by offset. Compressed entries are
  decompressed on the fly as a stream; seeking uses seek points held in
  memory (and the format's own block structure where it has one) and
  re-decodes from the nearest point. Memory for this is capped (R5.4). The
  design and its measured start and seek times must be recorded.
- R3.3 Formats are pluggable: adding a format later must not require touching
  the Jellyfin integration code.
- R3.4 **Missing dependency = that format is skipped, with a warning, and
  everything else keeps working.** If a format needs something the host does
  not have (a native library, an external tool), the plugin MUST detect that
  at start-up, disable only that format, log one clear warning, show the
  reason on the plugin's settings page ("RAR: unavailable - <what is
  missing>"), leave archives of that format completely untouched, and carry
  on with every other format. It MUST NOT crash, fail a library scan, or try
  to install anything on the host.
- R3.5 Files the server already understands MUST stay with the server:
  `.cbz .cbr .cb7 .cbt .epub` and other book formats, `.iso`, and anything
  else a built-in resolver claims.
- R3.6 **Archives inside archives are folders inside folders.** This is on by
  default and works for every combination of supported formats, including
  compressed inside compressed and a single compressed file inside an
  archive, read through without extracting to disk. A setting turns it off;
  inner archives are then ignored. Depth is limited (default 8, configurable)
  so that self-containing or endlessly nested archives cannot hang a scan;
  levels beyond the limit are ignored with a warning.

### R4. Seamless: an archive is a folder
- R4.1 Mapping. An archive `Name.ext` behaves exactly as a folder `Name`
  containing the archive's entries, in the place where the archive sits. A
  multi-volume set is one folder. A single compressed file `movie.mkv.gz`
  behaves exactly as the file `movie.mkv`. The same mapping applies at every
  level inside an archive (R3.6).
- R4.2 Indistinguishable. For every library type (Movies, Shows, Music, Music
  Videos, Home Videos and Photos, Mixed), a library of archives MUST produce
  the same result as the same content in plain folders: same items, types,
  names, hierarchy, seasons/episodes/albums, identification, media streams,
  runtime, chapters, external subtitles and audio, images, sort order, and
  the same behaviour for direct play, direct stream, transcoding, seeking,
  resume, subtitles, trickplay and downloads, on every client, with no client
  changes.
- R4.3 This is tested as a differential test (section 3, T2): the API output
  for an archive library is compared with a control library of plain folders.
  The only differences allowed are the ones listed in T2.
- R4.4 Nothing in the normal user interface may reveal that an item came from
  an archive.
- R4.5 Library scans, real-time monitoring (an archive added, replaced or
  removed while the server runs) and scheduled tasks MUST behave as they do
  for folders.

### R5. No harm, and nothing left behind
- R5.1 Installing the plugin MUST NOT change any existing item, its ID, its
  metadata, its images or any user's watch state, and MUST NOT change any
  server or library setting. Turning Full mode on is a separate action by
  the owner and repoints libraries as R7.3 describes.
- R5.2 Removing the plugin through Dashboard > Plugins (plus the restart
  Jellyfin itself asks for after any plugin change) MUST return the server to
  its pre-install state with **no manual step**: no leftover files anywhere
  (cache, data, configuration), no leftover database rows for archive items,
  no leftover scheduled tasks, no broken or unplayable entries shown to
  users, no errors in the log. Note: Jellyfin itself only deletes the
  plugin's own folder on uninstall, so the plugin must clean up everything
  else it created (see `docs/RESEARCH_NOTES.md`).
- R5.3 If the plugin's files are deleted by hand without the uninstall hook
  running, the server MUST still start, scan and play normally. The plugin
  MUST use only built-in item types and MUST NOT alter the database schema.
  In Full mode the archive items MUST disappear at the next scan, while
  ordinary content MUST stay available (R7.3): the links at the view paths,
  and the libraries pointing at them, therefore remain until the owner
  reinstalls and uninstalls, or repoints the libraries (owner decision
  2026-12-09: no loss wins over no leftovers). This is documented. In Basic mode this is a known, documented limitation (the
  server never removes such entries, see `docs/BLOCKERS.md` B3): the remedy,
  which MUST work and be documented, is to reinstall the plugin and
  uninstall it from the Dashboard.
- R5.4 **No extra disk space.** With default settings the plugin writes no
  media data to disk at all: no extraction, no cache, no temporary files.
  The only things it may write are its settings file and small bookkeeping
  (for example the list of entries in an archive), capped at 50 MB in total,
  kept under the server's own data directory and deleted on uninstall.
  Working memory for decompression and seek points is capped (default 256 MB
  across all streams, configurable); when the cap is reached, old seek points
  are dropped. An on-disk cache MAY be offered only as an opt-in setting that
  is off by default, capped, and deleted on uninstall; every acceptance test
  runs with it off. What Jellyfin itself writes for any media (transcode
  temp files, images, trickplay) is unchanged and not counted. Two small
  allowances (owner decisions 2026-12-07): NFO text may be copied to a
  private temp folder for the server's reader and deleted in the same call,
  with leftovers removed at start-up and uninstall; artwork found inside an
  archive may be copied into the item's metadata folder, under a setting
  (default on), with any single image over 10 MB skipped, and the total
  reported.
- R5.5 Hostile and broken input MUST be harmless: corrupt, truncated, empty,
  password-protected or unsupported archives are skipped with a warning and
  never fail a scan; decompression bombs and endlessly nested archives use
  no disk and stay inside the memory cap and depth limit; entry names with `..`, absolute paths, drive letters or symlinks
  are never followed or written anywhere; memory use stays bounded
  (streaming, never whole files in memory).
- R5.6 A library scan with the plugin installed MUST NOT be noticeably slower
  for libraries that contain no archives.
- R5.7 The plugin makes no outbound network connections and collects no
  telemetry; nothing leaves the machine. In Basic mode it may run one
  listener, on these conditions (owner decisions 2026-12-07): bound to
  127.0.0.1 only; every request needs the token; GET and HEAD (with ranges)
  only, and only for entries of archives inside library folders; the plugin
  never logs the token; a taken port is a clear error, never a silent switch;
  it stops on disable and uninstall. On Linux it also accepts connections
  only from the Jellyfin process and its ffmpeg/ffprobe children (peer found
  through /proc, no root); if the peer cannot be determined, the token alone
  decides and one warning is logged. The server itself writes item paths,
  and so the token, into its own logs: the user guide MUST say that the
  server's logs are private.

### R6. Follows the plugin conventions
- R6.1 Start from the official `jellyfin/jellyfin-plugin-template`, and keep
  its structure, analyzers, `TreatWarningsAsErrors`, nullable reference types
  and `.editorconfig`. Zero warnings.
- R6.2 Target the latest stable Jellyfin release and its .NET version at build
  time (check; do not assume). `build.yaml` / `meta.json` carry a unique GUID,
  correct `targetAbi`, category, owner, overview and changelog.
- R6.3 Packaged the way the official plugins are (JPRM-style zip plus a
  repository `manifest.json` with checksum), so it installs from a manifest
  URL.
- R6.4 Services registered through `IPluginServiceRegistrator`; logging
  through `ILogger`; settings through the standard configuration class and an
  embedded settings page; no static state that survives a reload.
- R6.5 Licence: GPLv3 (the binary links against GPLv3 Jellyfin packages).
  Every bundled dependency MUST have a GPLv3-compatible licence; note that
  the official unrar source is not. Record each dependency and its licence in
  `docs/DEPENDENCIES.md`.
- R6.6 Semantic versioning, a README for users, a changelog, unit tests and
  the template's CI workflows kept working.
- R6.7 Emby: its plugin API is a separate SDK and one binary cannot serve
  both. Keep all archive logic in a host-independent project so an Emby
  plugin can be added later; do not build the Emby plugin in this run (A2).

---

## 1a. Two modes (owner decision, 2026-12-07)

The Phase 1 gate showed that a plugin using only public APIs cannot make an
archive indistinguishable from a folder on Jellyfin 12.4 (`docs/BLOCKERS.md`).
The owner decided: one plugin, two modes. No upstream feature requests. No
patching of the server (R1.2 stands unchanged).

- R7.1 **One plugin, two modes.** Out of the box the plugin runs in Basic
  mode: it works at once and changes no server or library setting. When a
  usable FUSE is present, the settings page offers Full mode and the owner
  turns it on with one action, for all libraries or for chosen ones. No FUSE
  means a clear notice in the log and on the settings page, and Basic mode,
  never a failure (the missing-dependency rule, R3.4). The current mode and
  the reason for it are always shown on the settings page.
- R7.2 The mode is sticky. It changes only when the owner changes it, with a
  warning that the affected libraries' items will be re-created once. A
  mount that fails to come up is an error to report, not a reason to switch
  mode silently.
- R7.3 **Full mode** (owner decisions 2026-12-09). The plugin presents FUSE
  views in which every archive is a real folder at a real path, so the
  server's own code does everything and R4 applies in full.
  - **Separate views are the default.** For each library folder X the plugin
    mounts a view at its own path V. X itself is never covered, locked or
    changed: any program or user may read, add, remove and rename files in X
    while the server runs, and those changes appear in V.
  - **Paths never move in normal operation.** The view root defaults to a
    folder under the server's data directory, outside the plugin's own
    (versioned) folder. Each view's name is assigned once, stored, and stays
    the same across server restarts, machine reboots, plugin upgrades and
    port changes, so item ids, metadata, images and watch state are kept.
    Moving the real folder somewhere else is treated the way the server
    treats it without the plugin: it is a new library folder, with a new
    view and a rescan. There is no relocation feature. The view root can be
    changed only in an advanced setting, with a warning; nobody is expected
    to touch it.
  - **Views take no space.** A view is computed on demand. On disk there is
    only an empty mount-point folder per view.
  - **Switching.** Turning Full mode on repoints the chosen libraries from X
    to V through the server's public API, after the warning in R7.2. Turning
    it off, uninstalling, and disabling (wherever plugin code still runs)
    repoint them back. The plugin never repoints a library without the
    owner's action, except to switch back.
  - **Ordinary files are untouched by the view.** For the server, an
    ordinary file or folder in V behaves exactly as it does in X: read,
    write, delete and rename pass through, so deleting from the server and
    saving metadata next to media work as before. Archives, the pieces of
    split sets and everything inside them are read-only: they cannot be
    written, deleted, renamed or moved through the view (R2).
  - **When a view is not mounted** (before the plugin starts, after a crash,
    on disable, or with the plugin's files deleted by hand) ordinary content
    MUST stay available at the same paths and nothing may be lost. Evaluate,
    with measurements, leaving a link to X at V whenever V is not mounted;
    use it or something better.
  - One view per library folder, never one mount per archive. Archives are
    opened only when read, with a bounded number open at once. Views are up
    before the server's first scan and removed on shutdown, disable and
    uninstall. Mounting uses the host's unprivileged FUSE helper only.
    Nothing is extracted; R2 and R5.4 hold unchanged.
  - **A view is for the server only** (owner decision 2026-12-09, after a
    review of the code). This guards against accidents; it is not a security
    boundary, since such a process can reach X directly. It applies to
    separate and in-place views alike.
    1. Changes by path (create, mkdir, delete, rmdir, rename, truncate,
       chmod, chown, set times, and any open asking for write access,
       O_TRUNC, O_APPEND or O_CREAT) are accepted only when the calling
       thread belongs to the server's process.
    2. Opening a file for reading is accepted from the server's process and
       from any process descended from it (ffmpeg, ffprobe, a wrapper).
    3. Looking (lookup, getattr, readdir, statfs) is not restricted.
    4. An open handle is never re-checked: read, write, flush, fsync,
       release, and truncate or getattr on a handle are always served.
       FUSE reports no caller, or a different one, for several of these.
    5. The caller is the thread id FUSE reports, mapped to its process. The
       server's own threads MUST be recognised reliably and without
       scanning /proc. A caller whose process or ancestry cannot be read is
       refused for 1 and 2. Refusals are logged at most once a minute. If
       the host cannot identify child processes at all, Full mode says so
       on the settings page (R7.2) instead of serving views nothing can
       play from.
    So a clean-up or a backup of the server's data folder can neither
    delete media through a view nor copy the whole library through one.
  - **Opening for writing is a change.** Whatever is archive-owned for
    delete and rename is archive-owned for opening with write access,
    O_TRUNC, O_APPEND or O_CREAT, and for truncating an open handle. That
    includes an archive ignored because a real folder has its name. Opening
    such a file read-only still works.
  - **Recovery and checksum files** (`.par2`, `.rev`, `.sfv`) are
    archive-owned only when the same folder holds an archive; otherwise
    they are ordinary files, so a plain folder that contains one can still
    be deleted from the server as before.
  - **Links in the real folder.** A library folder that contains symbolic
    links (to files or folders, relative or absolute, pointing inside or
    outside X) gives the server the same items, playback and metadata
    through V as through X. Deleting or renaming such an entry acts on the
    link, never on what it points to. Broken links and loops behave as in
    X. A link never makes an archive-owned file writable. A library that
    uses links must not lose content when it is switched.
  - **Names differing only in case** (`Folder.jpg` beside `folder.jpg`) are
    separate files, as on the real filesystem. They must never make a
    folder fail to list, in either mode.
  - **In place is off by default.** An advanced setting lets the owner put
    the view on top of X instead, with no repointing, after a warning that X
    is then locked for every other program and user while the server runs.
- R7.4 **Basic mode.** Plugin only, no dependency, every platform. R4 applies
  with exactly three accepted exceptions:
  1. No Download for archive-backed items.
  2. Devices other than the server machine receive the stream through the
     server instead of direct play.
  3. Entries remain if the plugin is removed without its uninstaller (R5.3).
  Everything else the gate report lists as missing (B2, B5, B6: trickplay,
  external subtitles and audio, embedded and generated images, NFO and local
  artwork, episode/season/album identification) MUST be provided by the
  plugin so that it matches a plain folder.
- R7.5 **A mirrored feature fails alone.** Wherever Basic mode re-implements
  something the server does for real files, that feature is isolated. If it
  throws, or the server interface it relies on has changed, that one feature
  switches itself off, logs one warning saying it needs updating for this
  server version, shows the same on the settings page, and everything else,
  playback above all, carries on. A broken thumbnail generator must never
  take archive playback or a library scan down with it.
- R7.6 **Self-healing addresses (Basic mode).** If the server's port or base
  URL changes, the plugin corrects its items at start-up with no rescan and
  no lost watch state. While the plugin runs, an archive that is moved,
  renamed or deleted is handled the way a folder would be.
- R7.7 Both modes share the same archive library and the same settings,
  formats, limits and warnings. A user-facing document explains the two
  modes and their differences in plain words.

## 2. Decisions taken for the owner (change them in this file if wrong)

- A1 Target server: the latest stable Jellyfin (12.x on 2026-12-06).
- A2 Emby plugin: out of scope for this run; the code is structured for it.
- A3 Name collision (a real folder `Name` next to `Name.zip`): the real
  folder wins; the archive is ignored with a warning.
- A4 Password-protected archives: skipped with a warning. No password UI.
- A5 Archives inside archives: handled by default, depth limit 8 (R3.6).
- A6 Only media-relevant entries matter, but folder semantics apply to
  everything Jellyfin would normally read from a folder (`.nfo`, artwork,
  subtitles, `.ignore`).
- A7 If "save artwork/metadata into media folders" is on, nothing is written
  for archive-backed items (R2 wins) and nothing breaks.
- A8 Archive-backed items cannot be deleted from Jellyfin.
- A10 A plain media file cut into numbered pieces (`movie.mkv.001`...) is
  treated as that file, the same way a split archive is.
- A9 No disk cache by default. Memory cap 256 MB, bookkeeping cap 50 MB
  (R5.4). The price is time: seeking in a compressed entry means re-decoding
  from the nearest seek point, and "solid" RAR and 7z archives can only be
  decoded from the start of their block. The report must give measured
  numbers so the owner can judge whether the opt-in cache is ever worth it.

---

## 3. Acceptance tests (definition of done)

All tests run automatically from one command, `scripts/acceptance/run.sh`,
against a real Jellyfin server started fresh inside the sandbox, with remote
metadata providers disabled so results are deterministic. Fixtures come from
`scripts/make-fixtures.sh`; integrity is proved with `scripts/treeguard.py`.

- T1 Build and package: clean build with zero warnings; unit tests pass;
  package and manifest produced; the plugin is installed **through the
  repository manifest** (served locally), not by copying files.
- T2 Indistinguishable: for every variant under `archived/` (the `nested-*`
  variants included), and every library type, a normalised dump of the server API (items, hierarchy, media
  sources and streams, chapters, images present, playback info) equals the
  dump for `plain/`. Allowed differences, and nothing else: item IDs and
  values derived from them, `Path`, dates created/modified, ETags, file size
  and container bitrate where the container differs.
- T3 Playback: for every variant, each video and audio item is fetched by
  direct play with HTTP range requests at the start, middle and end; the
  bytes equal the bytes of the original file. One transcode and one remux
  session per variant complete, including a seek to the middle. Time to first
  byte and seek time are recorded in the report for stored, compressed and
  nested entries. Targets: stored entries start and seek within 1 second;
  compressed entries start within 3 seconds and seek back to an
  already-played position within 2 seconds. Missing a target is reported with
  the numbers, not hidden.
- T4 Untouched: `treeguard.py verify` passes for every media tree after the
  whole suite, in two configurations: media mounted or permissioned
  read-only for the server, and media fully writable.
- T5 No harm to existing content: API dump of a plain-folder library is
  identical before install, after install and scan, and after uninstall.
- T6 Clean uninstall: snapshot the server's data, config, cache and log
  directories and the database before install. After install, scan, playback,
  then uninstall through the API, restart, and one scan: no added paths
  (treeguard `--names-only`, ignoring only the server's own logs), no archive
  items or orphan rows in the database, no errors in the log, plain content
  still plays. Repeat with the plugin folder deleted by hand instead of
  uninstalled (R5.3).
- T7 Edge cases: every file under `edge/` is handled as section 1 says; the
  scan completes; warnings are logged; the bomb and the 12-level-deep archive
  write nothing to disk and stay inside the memory cap and depth limit; the
  incomplete split set is skipped whole with a warning naming the missing
  piece; the `.par2` file is ignored; the comic archive is still a Book; the collision and the
  plain neighbour behave as before.
- T8 Missing dependency: with one format's dependency made unavailable, that
  format is skipped with the warning in the log and on the settings page, its
  archives are untouched and not shown, and every other variant still passes
  T2 and T3.
- T9 Live changes: adding, replacing and removing an archive while the server
  runs is picked up like a folder change.
- T10 Lifecycle: disable/enable, upgrade to a higher version, reinstall after
  uninstall.
- T11 Scan cost: scan time of an archive-free library with and without the
  plugin differs by less than 10%. Method (owner decision 2026-12-07):
  discard one warm-up scan, then take five alternating pairs (without, with)
  and compare the medians. All samples are reported.
- T12 Scale: one stored archive larger than 4 GiB (sparse test data is fine)
  plays and seeks; 500 small archives scan without error.

- T13 Space: run the whole suite on the compressed and nested variants with
  default settings. Everything the plugin owns on disk stays under the 50 MB
  bookkeeping cap; the growth of the server's data, cache and temp
  directories is no more than 50 MB above the same run on `plain/`; no
  extracted media file exists anywhere outside the fixtures; peak server
  memory is measured against a plain control with the same number and kinds
  of libraries and items and reported with its causes. It is a documented
  figure, not a pass or fail criterion (owner decision 2026-12-09): it does
  not grow with library size and is bounded by the decoder cap plus the
  server's own work.
- T15 Other people's archives: generated fixtures only prove the plugin reads
  what our own tools write. Also run it against archives made by other tools
  and versions, taken from permissively licensed projects (MIT, Apache-2.0,
  BSD), at least the test collection of the SharpCompress project (MIT). For
  every archive in a supported format, the plugin's listing (names, sizes)
  and the bytes of every entry MUST equal what a reference tool (`7z`,
  `unrar`, `bsdtar`) produces; encrypted or unsupported ones are skipped
  cleanly. Record each source, commit and licence in `docs/TEST_DATA.md`. Do
  not copy third-party files into the repository; fetch them into `/tmp` at
  test time.
- T14 Nested setting: with archives-inside-archives turned off, inner
  archives are ignored, outer archives still pass T2 and T3 for their direct
  contents, and turning it back on restores the full result after a scan.

- T16 Modes: every test above runs once per mode. In Basic mode T2 also
  allows, and only allows, the differences that follow from R7.4: the
  download flag and endpoint, the delete flag, and the protocol and path
  fields of playback info. With FUSE unavailable the plugin starts in Basic
  mode with the notice; the forced-Basic setting works; switching mode warns
  first. Full-mode tests need FUSE in the sandbox: until the owner provides
  it they are reported as "not run", separately, and the Full-mode code is
  covered by tests that drive the filesystem operations without a mount.
- T17 Fails alone (R7.5): with each mirrored feature made to fail in turn,
  that feature is off with its warning and all other tests still pass.
- T18 Port change (R7.6): change the server port and restart; archive items
  play with no rescan and watch state is intact.
- T19 Moved archive (R7.6): move and rename an archive between scans and
  while the server runs; the result equals doing the same to a folder in the
  control library.
- T21 Separate views (R7.3), Full mode: while the server runs, another user
  adds, removes and renames files in X and the view and the library follow;
  X is never locked. View paths, item ids, metadata, images and watch state
  are the same after a server restart, a container restart and a plugin
  upgrade.
  The view root holds only empty folders on disk. Deleting an ordinary item
  from the server, and saving metadata and artwork next to media, behave as
  in the plain control; an archive cannot be deleted, renamed or moved
  through the view. Switching Full mode on, off and uninstalling repoint the
  libraries as R7.3 says. With the view down in each of the four ways R7.3
  lists, ordinary content stays listed and playable. In-place is off unless
  the advanced setting is turned on.
- T22 View safety (R7.3), Full mode, through a real mount, with one build:
  the binary tested is the binary packaged, and the plugin contains no
  test-only switches.
  (a) Written and seen failing first, before the caller check exists, and
  run from the process that owns the mount: an archive that lost a name
  collision cannot be opened with write access, O_TRUNC or O_APPEND, nor
  truncated through an open handle; a read-only open of it works.
  (b) A process running as the server's user that is neither the server
  nor descended from it cannot open a file through a view and cannot
  delete, create, write, truncate or rename anything through it; `rm -rf`
  and a recursive copy of the views folder while the server runs leave the
  real folder identical (treeguard) and copy no media. During the same
  test the server deletes an ordinary item and saves artwork next to
  media through that view, and a direct play and a transcode complete.
  (c) A library folder holding symbolic links to files and to folders,
  relative and absolute, inside and outside X, plus a broken link, gives
  the same items in the view as in the plain control, and switching it to
  Full mode loses nothing; deleting a linked item removes the link only.
  (d) A folder holding two names that differ only in case lists and plays
  in both modes.
- T20 Basic-mode orphans (R5.3): after deleting the plugin folder by hand,
  the server starts, scans and plays plain content normally; reinstalling
  and uninstalling from the Dashboard removes every leftover entry.

For T6 and T20 the leftover check ignores empty folders that the server
itself leaves behind for any removed item, as measured on a plain library
with no plugin installed, and, in Full mode with the plugin's files deleted
by hand, the links at the view paths and the views folder that R5.3 now
keeps, and the server's own removal of data filed under item ids that
changed when the library was repointed (owner decisions 2026-12-09).

A test that cannot run is a failure, not a pass. Tests MUST NOT be weakened,
skipped or special-cased to make them pass.

---

## 4. If something cannot be done

If a requirement cannot be met inside R1 (public plugin APIs only), Claude
Code MUST NOT quietly lower the bar or break R1/R2/R5 to get there. It
records the evidence in `docs/BLOCKERS.md` (what was tried, the exact server
code that prevents it, the closest compliant alternative and what the user
would notice), finishes everything else, and reports it at the top of
`docs/REPORT.md`.
