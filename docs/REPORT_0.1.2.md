# Test report: Archive Folders 0.1.2.0

Date: 2026-12-25. The reports for 0.1.1.0 (`REPORT_0.1.1.md`) and 0.1.0.0 (`REPORT.md`) still stand
for what they covered. Results: `docs/review-0.1.2/`.

## Where and how
- **Workspace:** as for 0.1.1.0 (Ubuntu 24.04 container, FUSE 3, Jellyfin 12.4 and jellyfin-ffmpeg
  8.1.3 built from source, fixtures made by `scripts/make-fixtures.sh` and
  `scripts/extra-tests/make_media_types.py`).
- **Package:** the extra tests (sections 1 to 8) ran on GitHub's own build of the release commit
  (Build workflow, .NET SDK 10.0.405), not on a local one. The published package (MD5
  `c00f0fc5c7a05abc0bf15b4f97c1ffbc`) was then installed from the catalogue on a fresh server, and
  0.1.1.0 updated to it by the server's own update task: items, played marks and modes kept, no errors.
  The acceptance suite (section 9) builds its packages itself, from the same source.
- **Archives never modified:** `treeguard.py verify` OK on all three sets of fixtures after every run.

## Read this first: what fails or is unproven
1. **Full mode, plugin folder deleted by hand (T6 second half, T20)** fails as in every version
   (blocker B7): the server's next scan removes the archive items. Uninstall on the Dashboard.
2. **What Basic mode does not show** for items inside archives is unchanged from 0.1.1.0: photo and
   epub details, lyrics, extras, trailers and theme media, `CD1`/`CD2` albums, the album of a
   music-video NFO. Several versions of one film are not grouped in either mode.
3. **The settings page** ran with the form elements, dialogs and six themes of Jellyfin's web client
   12.4 against a real server, but not inside the complete web client, and not in the mobile apps.
   The light colour of the Save button in the Apple TV theme (2.9 to 1) is Jellyfin's.
4. **A share that is away** was simulated by moving the folder, and by an empty folder in its place.
   No real network share was unplugged. A share that hangs instead of failing was not tested.
5. **A server killed by force under load, in a container where it does not run as root**, stays behind
   as a dead process that keeps its port (section 3). It needs root on the host, or a restart of it.
6. **Power cuts are simulated:** ext4 shut down without a flush, in a container. No machine lost its
   power, and no other file system was tried.
7. **Not tested:** Windows and macOS, real client apps, DVD/Blu-ray folders, picture subtitles.

## 1. Names in item paths (security)
Jellyfin puts the address of an archive item in double quotes on ffmpeg's and ffprobe's command
lines, without escaping. In 0.1.0.0 and 0.1.1.0 a double quote in a name inside an archive, or in
an archive's own name, ended the quoted part, and the rest was read as options: a scan of a
prepared archive made ffprobe write files into the server's working folder. Basic mode only; Full
mode gives the server ordinary paths.

Now `"`, `\`, control characters, `%`, `#` and `?` are written as escape codes in the address, the
listener refuses addresses that are not in that form, and items get their titles from the real
names. `hostile_names.py`: nine films with such names (four made to look like options), as zip and
as tar, against plain twins; metadata, bytes, transcodes and subtitles.

| | 0.1.1.0 | 0.1.2.0 |
|---|---|---|
| Basic mode | fails: files written, films without streams, escape codes in titles | **all equal, nothing written** |
| Full mode | | **all equal, nothing written** |

Existing items with such names are made again at the first scan (section 6). Unit tests:
`VirtualPathsTests`; the acceptance fixtures now contain a quoted name (T7).

## 2. A library folder that is away
`leaving.py`: a library with two folders, one of them gone (missing, or an empty mount point),
films played and marked as favourites.

| Part | 0.1.1.0 | 0.1.2.0 |
|---|---|---|
| Full mode turned off, folder missing | fails | **passes** |
| Full mode turned off, folder an empty mount point | fails | **passes** |
| Basic mode for every library | fails | **passes** |
| Plugin disabled, and enabled again | fails | **passes** |
| Plugin uninstalled | fails | **passes** |
| Library scan in Basic mode | fails | **passes** |
| Library covers at uninstall | fails | **passes** |

Passes means: no folder, film, played mark or favourite is lost, neither while the folder is away
nor once it is back; the settings page and the log say what is wrong. An archive that is really
deleted still goes at the next scan.

## 3. Crashes and power cuts
`power_cut.py`: the server's folders are on a disk image. At evenly spread moments of an action the
file system is shut down without a flush (what was not on the disk is lost), every process is killed,
the disk is mounted again and the server is started once. Then, with nobody touching anything, every
film must be there exactly once, play its original bytes and have its played mark and favourite, the
playlist be whole, the library's folders right, and a library scan change nothing.

| The power goes while | without these changes | 0.1.2.0 |
|---|---|---|
| Full mode is being turned on | 4 of 4 bad: the library keeps a folder too many | **0 of 8 bad** |
| Full mode is being turned off | 3 of 3 bad, once with films listed twice and not playing | **0 of 16** |
| Full mode is turned on, off in place | not run | **0 of 8, 0 of 8** |
| a library scan runs: first one in Basic mode, one in Full mode | not run | **0 of 5, 0 of 8** |
| the token is being replaced | 0 of 3 | **0 of 8** |
| settings are saved without pause (ext4 without its safeguard for rewritten files) | 0 of 8 | **0 of 8** |
| the plugin is being disabled, uninstalled | not run | **0 of 8, 0 of 8** |
| nothing; then a start without FUSE, a start before the drive with the films is there | the late drive's films do not play | **all well**, a late drive within 48 s |

| The server is restarted in an orderly way while | before | 0.1.2.0 |
|---|---|---|
| Full mode is being turned on | 3 of 3 bad, films listed twice | **0 of 8** |
| Full mode is being turned off | 2 of 3 bad | **0 of 15** (*) |
| a library scan runs in Full mode | 1 of 3 bad: films gone, and playlist entries with them | **0 of 8** |

(*) One more round was spoiled by the test itself: it was reading a film through the view in the second
the switch was finished and the view went. A film that plays while its library leaves Full mode stops.

The last 3 rounds of each part (11 and 8 when turning Full mode off) ran on the release build, the first 5
on the same code before two small fixes that do not concern this.

**Under load** (`load-basic`, `load-full`): twelve films played at once, three of them converted, and one
library scan after the other.

| | Basic mode | Full mode |
|---|---|---|
| The power is cut | **0 of 8 bad** | **0 of 8 bad** |
| The server alone is killed, and started again at once | **0 of 8** | **0 of 8**; before: cannot be started again |
| An orderly restart | **0 of 8** | **0 of 8** |

- **The server that could not be started again:** killed while it read through its own view, the
  process stayed as a zombie and kept its port; ten starts in 90 s failed. `leaving.py crash` kills the
  server at rest and while it reads: before, stuck in 3 of 3 kills under load; now the process and its
  port are gone and the links back every time (20 of 20 on the release build). The same as an ordinary user with the
  `fusectl` file system mounted, as systemd does: 8 of 8, all within 2 s.
- **What is left:** as an ordinary user without `fusectl` (a container), the process stays until its
  connection is ended by hand; the command in the user guide does it (tried). The same when the
  watchdog is killed together with the server.
- **Times:** a stop took 9 to 16 s in Basic mode and 3 to 5 s in Full mode, a start after a kill 17 to
  56 s, with the load going on. Jellyfin without the plugin, under the same load: 12 to 13 s, and 25 to
  36 s.
- Saving settings the server's way did not go wrong in these cuts either. It was changed because
  nothing guarantees that.

## 4. Settings
`settings_checks.py`, 35 of 35: the server refuses a views folder that is relative, inside or around
a library folder, or not writable, a port outside 1 to 65535, and unknown formats and features; the
rest of the settings stays as it was. A settings file with a bad port or views folder edited by hand
does not stop the server or its scans, and a good port saved afterwards works without a restart.
Uninstalling removes the folders the plugin made and no others.

## 5. The settings page
`settings_page.py`, 38 of 38, no script errors: every switch, saving, what the server refuses and how
the page says so, replacing the token (old address refused, items made again, watch state kept), the
port, the per-library buttons, a reload. Every control has a description. Contrast of all text the
page decides about, in all six themes: at least 5.2 to 1; the notices at least 9.5 to 1. Screenshots:
`settings-dark-notices.png`, `settings-light-notices.png`.

## 6. Update from 0.1.1.0
`upgrade.py`, 10 of 10: the published 0.1.1.0 replaced by this package, with libraries in both modes.
Same items, played marks and settings, the Full mode library still in Full mode, no duplicates, and
nothing changes at a second scan. Items whose title showed escape codes have their real names;
films that could not play because of a quote in the name are there and play.

## 7. Install, download tweak, mode for all libraries
`release_checks.py`: installed through a repository manifest, Active, with its image, in Basic mode,
every option off. The tweak gives the original bytes when on and Jellyfin's own answers when off.
"Full mode for every library" reached all libraries after 15 s, a library added later after 25 s, a
folder added later after 25 s; "Basic mode for every library" switched all back after 30 s, with no
view or mount left. `downloads.py`: 64 of 64 items give the original bytes; permissions as for plain
files. `photo_viewer.py`: 8 of 8 photos open in Full mode, and in Basic mode with the tweak.

## 8. Media types and library folders
`media_types.py` in both modes and `folders.py`: the same results as for 0.1.1.0, item by item. Only
times and random tokens differ.

## 9. Acceptance suite (T1-T22)
`scripts/acceptance/run.sh`: 34 archive variants, the SharpCompress collection.

- **Basic mode: 28 of 28 pass** (`acceptance-summary-basic.txt`).
- **Full mode: all pass except T6 (second half) and T20**, blocker B7 (`acceptance-summary-full.txt`).
- After these runs one more change went in (no database errors while a library is switched, below). The
  tests that switch libraries were run again with it, in Full mode: T1, T2, T5, T9, T10,
  T16, T19, T21, T22 and the identity test pass, T6 and T20 as above, now without errors in the log
  (`acceptance-run-full-switching.log`).

Found by the suite on the way, and fixed:
- The status request behind the settings page failed when the server deleted an item's folder at that
  very moment, as it does while many libraries are switched.
- While a library was switched to Full mode, the background check of archive items could refresh an item
  that had just been removed, and the server's database logged errors. Nothing was lost.

Earlier runs had failures that lay in the test scripts (DECISIONS 2026-12-24): T5 sent Enable while the
server checked for updates, and T21 looked for a link some milliseconds early. A person who enables the
plugin within seconds of a restart can meet the first: enable it again.

Scan time of a library without archives (T11): +6.9 % in Basic mode and +3.1 % in
Full mode; the day before +1.2 % and +1.4 % on a faster machine. The limit is 10 %.

## 10. Build
- Zero warnings. Unit tests 176 and 104, all pass, here and on GitHub.
- The same commit and SDK give the same zip: a commit built twice on GitHub's machines gave the
  same MD5, and so did builds in different folders here. Another .NET SDK version gives other DLLs, so `global.json` pins it.
  A fresh clone of the tag v0.1.2.0 gave the published zip.
- CodeQL (security and quality queries): no security finding.

## Commands
As in `REPORT_0.1.1.md`, and:
- `scripts/extra-tests/hostile_names.py Basic|Full OUT.json`
- `scripts/extra-tests/leaving.py OUT.json [part ...]`
- `CUTS=5 scripts/extra-tests/power_cut.py OUT.json [part ...]` (as root)
- `scripts/extra-tests/settings_checks.py OUT.json`
- `scripts/extra-tests/settings_page.py WEB_CLIENT_DIR OUT_DIR`
- `scripts/extra-tests/upgrade.py OLD NEW OUT.json`
