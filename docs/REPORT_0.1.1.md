# Test report: Archive Folders 0.1.1.0

Date: 2026-12-17. Written for the owner; the 0.1.0.0 report (`REPORT.md`) still stands for what
it covered.

## Where and how
- **Not the original sandbox.** A fresh workspace (Ubuntu 24.04 container, 2 CPUs, 8 GB, FUSE 3,
  root), set up the same way as `ENVIRONMENT.md`: Jellyfin server 12.4 built from source at tag
  `v12.4` (83d0d0e7), and jellyfin-ffmpeg 8.1.3-2 built from source at tag `v8.1.3-2` (7250de83)
  with all 106 of Jellyfin's patches and a minimal codec set (x264, mp3lame, vorbis, opus, vpx,
  theora, webp). No web client. Fixtures regenerated with this host's tools (rar 7.00 plus rar
  6.24 for RAR4, Info-ZIP zip, 7-Zip, xz, zstd): they differ from the originals only in byte sizes,
  so split sets have different piece counts (530 archived entries instead of 544).
- **Media-type tests** are new (`scripts/extra-tests`, README there): every library type against
  plain twins on one server. First run against the **published 0.1.0.0 zip** (downloaded from the
  GitHub release; md5 `5fccec5bbd624558111ae5685d165a5e`, equal to the manifest), then against
  0.1.1.0.
- **Archives never modified:** `treeguard.py verify` after every run below: OK.

## Read this first: what fails or is unproven
1. **Basic mode differs from a plain folder for more than films, shows and music** (section 1).
   Photo details, epub details, lyrics, extras/trailers/theme media, `CD1`/`CD2` albums and the
   album of a music-video NFO are missing for items inside archives. Not fixed in 0.1.1; the
   README and user guide now say so.
2. **Several versions of one film are not grouped in either mode.** In Full mode the second
   version hits a database foreign-key error when the library switches from Basic to Full
   (`Probe Provider ... SQLite Error 19: 'FOREIGN KEY constraint failed'`); a rescan and a full
   refresh do not fix it. Not fixed.
3. **A distribution ffmpeg turns off external subtitles and audio for all archive items in Basic
   mode.** The plugin always passes `-only_first_vframe` (a jellyfin-ffmpeg option); with a stock
   ffprobe the output is empty, the first video item throws, and the feature guard switches the
   feature off server-wide. Jellyfin itself checks for the option first. Documented, not fixed.
4. **"One mode per folder" is not enforced with "Choose per library"** (section 4). "Full mode
   for every library" avoids it.
5. **Full mode, plugin folder deleted by hand (T6 second half, T20)** fails as in 0.1.0
   (blocker B7). Unchanged.
6. **Not tested:** DVD/Blu-ray folder rips, picture subtitles (PGS, VobSub), `.strm` files,
   any real client app (everything here goes through the server's API, with the web client's
   own URLs where it matters), Windows and macOS.
7. **H.264 reference-frame count** (`RefFrames`) differed in Basic mode in this workspace (archive
   4, plain 1). The server's own probe did not use the first-frame option here although the
   ffprobe built has it; the original sandbox (same ffmpeg version) showed no difference. Taken
   as an artefact of this workspace, not investigated further.

## 1. Media types (published 0.1.0.0, jellyfin-ffmpeg)
Archive libraries (zip stored and tar.gz) against plain twins, normalised dump (the suite's T2
comparison) plus what clients fetch.

| Library type | Basic mode | Full mode |
|---|---|---|
| Movies: avi, ts, webm, mov, wmv, ogv, mkv with attachments; external `.vtt`, `.ass`, `.mka` | playback and transcode equal; external subtitles and audio equal (with jellyfin-ffmpeg); extras, trailers, theme song and theme video missing; versions not grouped | equal except versions not grouped |
| Shows: specials, `S01E02-E03`, episode thumb, season poster, extras, theme | equal except extras and theme song missing | equal |
| Music: mp3, m4a, ogg, opus, wav, alac; embedded covers; `.lrc`, `.txt`, embedded lyrics; `CD1`/`CD2` | playback equal; no lyrics; multi-disc album gets an extra folder level | equal |
| Music videos (with NFO) | equal except the NFO's album | equal |
| Home videos and photos: jpg (EXIF, rotated), png, webp, gif, tiff, bmp; videos | photos show (image endpoint) but have no date taken, camera, size; Download 404 | equal (photo albums' generated image appears a scan later, as in the plain library) |
| Books: epub, PDF, cbz, m4b with chapters, folder of mp3 | epub details missing; Download 400 | equal |
| Mixed | equal | equal |

Every video and audio item: direct-play bytes equal at start, middle and end, and a transcode
completes, in both modes.

## 2. Photos in the web client (owner's report)
The web client 12.4 opens a photo through the Download URL when the user may download
(`slideshow.js`, `getImgUrl`). Fresh server, every photo opened the way the viewer does:

| | plain | zip | tar.gz |
|---|---|---|---|
| Basic mode (0.1.0.0) | 8/8 | 1/8 (the one is a loose file, not in an archive) | 0/8 |
| Basic mode, downloading off for the user | 8/8 | 8/8 | 8/8 |
| Full mode | 8/8 | 8/8 | 8/8 |

## 3. Download tweak (0.1.1.0, ADR 0007)
Final 0.1.1.0 zip, Basic mode, fresh servers (`review-0.1.1/0.1.1.0-downloads.txt`,
`0.1.1.0-photo-viewer.txt`, `0.1.1.0-release-checks.json`):
- **Off by default.** Out of the box the archived photo answers 404 and the book 400, as in
  0.1.0; turned on, both give the original bytes; turned off again, 404 and 400 again (no
  restart either way).
- **On:** all 64 archived items of every kind (photos, epub, PDF, comic, audiobooks, songs,
  videos; zip and tar.gz) give the original bytes, whole and for a range request (206). Plain
  items: unchanged. A folder inside an archive: the server's own 400.
- **Permissions as for plain files:** user without download permission 403 (plain twin 403);
  user without access to the library 404 (plain twin 404); no login 401.
- **Photo viewer** (the web client's own URLs): 8/8 photos open from zip and from tar.gz with the
  tweak on; 1/8 and 0/8 with it off.
- **Media-type run with the tweak on** (`0.1.1.0-media-types-basic-tweak-on.json`): Home videos
  and Books now have 0 client differences (downloads equal); the metadata differences of section
  1 remain, as expected.

## 4. Several folders per library, and Basic/Full overlap (0.1.0.0)
- One library with three folders, two named `Movies`: Full mode gives three distinct views, all
  mounted, every film present, none served through Basic mode; off again restores all three.
- A folder added to a library in Full mode stays in Basic mode and the library shows as Basic.
- One folder in two libraries, Full mode for one: the folder is served by both modes at once, and
  the switch removed the other library's archive film until its next scan.
- Nested folders (library Outer = X, Inner = X/Sub), Full for Outer: Inner's archive is served
  in Basic mode while Outer serves it through the view.
- In place: no duplicates, nothing served through Basic mode.

## 5. Mode for all libraries (0.1.1.0, ADR 0008)
Final 0.1.1.0 zip (`0.1.1.0-release-checks.json`), libraries L1 (two folders), L2 and L3 (the
same folder), Basic mode, then "Full mode for every library" set through the configuration only
(no switch requested, so the periodic check does it):
- every library in Full mode after 15 s; no item anywhere served through Basic mode, the shared
  folder read through one view by both libraries;
- a library added later: Full mode after 25 s; a folder added to L1 later: after 25 s;
- back to "Choose per library": the libraries stay in Full mode (sticky, R7.2);
- a folder then added to L4 stays in Basic mode (L4 partly in Full mode); "Basic mode for every
  library" switches every library back within 30 s, L4 included, with no view or mount left.
Also T16 of the suite (94 libraries, forcing Basic switches them all back) passes in Full mode.
The settings page itself: section 8.

## 6. Install through a repository manifest, logo (0.1.1.0)
Final 0.1.1.0 zip through a local repository manifest whose `imageUrl` points at the logo:
installed and Active, version 0.1.1.0, `HasImage` true, `/Plugins/{id}/{version}/Image` a
1280x720 PNG; mode after install Basic; defaults DownloadTweak, FullModeForAll and
ForceBasicMode all false. The GitHub address of the logo answers only once the logo is pushed;
until then a server cannot fetch it, which exposed a Jellyfin race (section 7, T5).

## 7. Acceptance suite (T1-T22), both modes, 0.1.1.0 code
`scripts/acceptance/run.sh`, both modes, 34 archive variants, the SharpCompress collection at
the same commit as before, on the 0.1.1 code (`review-0.1.1/0.1.1.0-acceptance-summary.txt`,
`0.1.1.0-acceptance-run.log`). Build: zero warnings; unit tests 155/155 and 28/28 (one new:
defaults change nothing).

- **Full mode:** every test passes except T6 (second half) and T20, which fail exactly as in run
  20 of 0.1.0 (blocker B7, plugin folder deleted by hand). T5 and T10 pass, including the upgrade
  0.1.0.0 -> 0.1.1.0 through the manifest with items and watch state kept.
- **Basic mode:** every test passes except the lifecycle test, which crashed at T5: after
  Disable, restart, Enable, restart, the plugin was still Disabled, so T6, T10 and T20 did not
  run. Cause (DECISIONS 2026-12-17, `0.1.1.0-enable-race.txt`): Jellyfin rewrites each plugin's
  status on every catalogue refresh and first tries to fetch a missing plugin image; with the
  logo address not answering, a refresh begun while Disabled finished after the Enable and wrote
  Disabled back (1 of 2 tries; 0 of 2 with the logo served). Fixed in the harness: its local
  repository now serves the logo, like the package. Full mode's half ran with the fix. Basic's
  lifecycle test rerun on its own (`0.1.1.0-acceptance-basic-lifecycle-rerun.log`): **T5, T10,
  T6 and T20 pass**, upgrade 0.1.0.0 -> 0.1.1.0 included.
- Fixtures: `treeguard verify` OK before and after, both modes (530 / 23 / 26 entries).

## 8. The settings page in a browser (0.1.1.0)
Jellyfin's web client could not be built here (one of its dependencies downloads from a GitHub
archive address this workspace's proxy refuses). `scripts/extra-tests/settings_page.py` instead
loads the plugin's own `configPage.html` in headless Chrome, served from the server's origin,
with a thin stand-in for the two web-client objects it calls (`ApiClient`, `Dashboard`) that
passes everything to the real server API (`review-0.1.1/0.1.1.0-settings-page.json`). No script
errors. Loads with "Choose per library" and the tweak off; the tweak's README link is correct;
saving "Full mode for every library" with the tweak asks for confirmation, stores both settings
and switches both libraries within 3 s, then disables the per-library buttons with a note;
"Basic mode for every library" switches them back within 6 s; "Choose per library" with the
tweak off is stored and re-enables the buttons; a reload shows what was saved. Not checked:
Jellyfin's own styling of the page (no web client).

## Commands
- Fixtures: `scripts/extra-tests/make_media_types.py /tmp/mt`, `scripts/make-fixtures.sh`
- Media types: `AF_PLUGIN_DIR=... [AF_DOWNLOAD_TWEAK=1] scripts/extra-tests/media_types.py Basic|Full OUT.json`
- Photos: `scripts/extra-tests/photo_viewer.py`; downloads: `scripts/extra-tests/downloads.py DIR`
- Settings page: `scripts/extra-tests/settings_page.py OUT.json` (needs Playwright and Chrome)
- Folders: `scripts/extra-tests/folders.py OUT.json`; release: `scripts/extra-tests/release_checks.py dist OUT.json`
- Suite: `scripts/acceptance/run.sh`
- Results: `docs/review-0.1.1/`
