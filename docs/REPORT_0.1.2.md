# Test report: Archive Folders 0.1.2.0

Date: 2026-12-24. The reports for 0.1.1.0 (`REPORT_0.1.1.md`) and 0.1.0.0 (`REPORT.md`) still stand
for what they covered. Results: `docs/review-0.1.2/`.

## Where and how
- **Workspace:** as for 0.1.1.0 (Ubuntu 24.04 container, FUSE 3, Jellyfin 12.4 and jellyfin-ffmpeg
  8.1.3 built from source, fixtures made by `scripts/make-fixtures.sh` and
  `scripts/extra-tests/make_media_types.py`).
- **Package:** the extra tests (sections 1 to 7) ran on GitHub's own build of the release commit
  (Build workflow, .NET SDK 10.0.405, MD5 `e40ecf20a067693111912490c25be97c`), not on a local one.
  The acceptance suite (section 8) builds its packages itself, from the same source.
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
5. **Not tested:** Windows and macOS, real client apps, DVD/Blu-ray folders, picture subtitles.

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

Existing items with such names are made again at the first scan (section 5). Unit tests:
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

The server killed in Full mode, 20 times: the links to the real folders were back every time, 1.2
to 3.1 s after the kill.

## 3. Settings
`settings_checks.py`, 35 of 35: the server refuses a views folder that is relative, inside or around
a library folder, or not writable, a port outside 1 to 65535, and unknown formats and features; the
rest of the settings stays as it was. A settings file with a bad port or views folder edited by hand
does not stop the server or its scans, and a good port saved afterwards works without a restart.
Uninstalling removes the folders the plugin made and no others.

## 4. The settings page
`settings_page.py`, 38 of 38, no script errors: every switch, saving, what the server refuses and how
the page says so, replacing the token (old address refused, items made again, watch state kept), the
port, the per-library buttons, a reload. Every control has a description. Contrast of all text the
page decides about, in all six themes: at least 5.2 to 1; the notices at least 9.5 to 1. Screenshots:
`settings-dark-notices.png`, `settings-light-notices.png`.

## 5. Update from 0.1.1.0
`upgrade.py`, 10 of 10: the published 0.1.1.0 replaced by this package, with libraries in both modes.
Same items, played marks and settings, the Full mode library still in Full mode, no duplicates, and
nothing changes at a second scan. Items whose title showed escape codes have their real names;
films that could not play because of a quote in the name are there and play.

## 6. Install, download tweak, mode for all libraries
`release_checks.py`: installed through a repository manifest, Active, with its image, in Basic mode,
every option off. The tweak gives the original bytes when on and Jellyfin's own answers when off.
"Full mode for every library" reached all libraries after 20 s, a library added later after 20 s, a
folder added later after 25 s; "Basic mode for every library" switched all back after 35 s, with no
view or mount left. `downloads.py`: 64 of 64 items give the original bytes; permissions as for plain
files. `photo_viewer.py`: 8 of 8 photos open in Full mode, and in Basic mode with the tweak.

## 7. Media types and library folders
`media_types.py` in both modes and `folders.py`: the same results as for 0.1.1.0, item by item. Only
times and random tokens differ.

## 8. Acceptance suite (T1-T22)
`scripts/acceptance/run.sh`: 34 archive variants, the SharpCompress collection. The code is that of the
release commit; the runs differ only in the test scripts.

| Run | Basic mode | Full mode |
|---|---|---|
| 1, both modes (`acceptance-summary-1.txt`) | 21 pass, T1, T5 and T13 fail; T6, T10 and T20 did not run | 26 pass, T1, T6, T20 and T21 fail |
| 2, all of Basic mode, and T1 and T21 of Full mode (`acceptance-summary-2-basic.txt`, `acceptance-run-2-full-t1-t21.log`) | **28 pass, 0 fail** | T1 and T21 **pass** |

What remains is **T6 (second half) and T20 in Full mode**, blocker B7. The other failures of run 1:
- **T1**, both modes: one unit test measures that slow seeks do not delay other reads. It missed its
  time limit while other builds ran on the same two processors. Unchanged test, passes on an idle
  machine and in every run on GitHub.
- **T5** in Basic mode, and with it T6, T10 and T20: Jellyfin's own update check after start-up wrote
  the plugin's old Disabled state over the suite's Enable. The suite now waits for that check
  (DECISIONS 2026-12-24). A person who enables the plugin within seconds of a restart can meet the
  same: enable it again.
- **T13** in Basic mode: looked for media copied to disk and found the files of a second set of
  fixtures that was being made in `/tmp` at the time. None in run 2, and none in Full mode.
- **T21** in Full mode: looked for the link after a crash a few milliseconds early (DECISIONS
  2026-12-24, and section 2: 20 of 20 kills). Same time limit, now waits for the link itself.

Scan time of a library without archives: +1.2 % in Basic mode and +1.4 % in Full mode (T11).

## 9. Build
- Zero warnings. Unit tests 176 and 96, all pass, here and on GitHub.
- The same commit and SDK give the same zip: the release commit built twice on GitHub's machines gave
  the same MD5, and so did builds in different folders here. Another .NET SDK version gives other DLLs, so `global.json` pins it.
- CodeQL (security and quality queries): no security finding.

## Commands
As in `REPORT_0.1.1.md`, and:
- `scripts/extra-tests/hostile_names.py Basic|Full OUT.json`
- `scripts/extra-tests/leaving.py OUT.json [part ...]`
- `scripts/extra-tests/settings_checks.py OUT.json`
- `scripts/extra-tests/settings_page.py WEB_CLIENT_DIR OUT_DIR`
- `scripts/extra-tests/upgrade.py OLD NEW OUT.json`
