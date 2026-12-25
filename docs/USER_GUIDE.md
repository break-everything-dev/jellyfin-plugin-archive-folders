# Archive Folders: user guide

Archive Folders lets your Jellyfin libraries contain archives (zip, rar, 7z, tar, gz, bz2, xz, zst,
split sets such as `.part1.rar` or `.7z.001`, and archives inside archives). Each archive shows up
as the folder or file it contains: a `Movie (2008).zip` holding `Movie (2008).mkv` and a poster
appears exactly as a `Movie (2008)` folder would. Nothing is ever unpacked to disk, and your
archives are never changed.

Archive Folders is an independent project, not affiliated with or endorsed by the Jellyfin project.
It makes no outbound connections and collects nothing. The README lists
[what it connects to](../README.md#what-it-connects-to) and
[everything it adds to a server](../README.md#what-it-adds-to-your-server).

## The two modes

The plugin has two modes, Basic and Full. **Out of the box every library is in Basic mode**: the
plugin works at once, on every system, and changes none of your settings. The top of the settings
page (Dashboard > Plugins > Archive Folders) always shows the mode of each library, and why.

**Mode for all libraries** (settings page) decides how modes are chosen:

- **Choose per library** (the default): you switch single libraries in the Full mode section.
- **Full mode for every library**: every library is switched to Full mode, and so is any library
  or library folder you add later, within a minute. This also keeps one folder that sits in two
  libraries from being read in both modes at once.
- **Basic mode for every library**: every library in Full mode, even partly, is switched back, and
  Full mode is not offered.

Each library that changes mode has its items re-created once; watch state, favourites, resume
positions, playlists and collections are carried over.

| | Basic mode | Full mode |
|---|---|---|
| Runs on | every system Jellyfin runs on | **Linux on x86-64 (64-bit Intel or AMD) only**, with FUSE |
| Turned on | out of the box | by you, per library or for all libraries |
| Downloads, direct play to other devices | no (streamed through the server) | yes |

**Full mode needs Linux on x86-64.** On ARM (Raspberry Pi, most NAS boxes, Apple Silicon),
Windows and macOS only Basic mode is available; the settings page says so.

### Full mode (Linux on x86-64 with FUSE, turned on by you)

In Full mode Jellyfin sees each archive as an ordinary read-only folder, so it treats archive
contents exactly like any other files. Downloads, direct play on every device, subtitles,
artwork, NFO files, trickplay and everything else work as they do for folders.

**What it needs.** Linux on x86-64 (64-bit Intel or AMD; not ARM) with FUSE: the `fuse3` package, `/dev/fuse`, and the `fusermount3` helper.
In Docker, pass FUSE into the container with `--device /dev/fuse --cap-add SYS_ADMIN`. On hosts
with AppArmor also add `--security-opt apparmor:unconfined` (or a profile that allows mounting).
On SELinux hosts the archive view is labelled `fusefs_t`, and a confined Jellyfin may need the
boolean `use_fusefs_home_dirs` or a local policy that allows reading `fusefs_t`. The plugin never
asks for root and never mounts anything as root; it uses only the system's unprivileged FUSE
helper. When FUSE is usable, the settings page offers Full mode; when it is not, the page says
why.

**Turning it on.** On the settings page, tick the libraries you want (or all of them) and press
**Turn Full mode on for the checked libraries**. The page warns you first: the items of those
libraries are made again once, which costs about one scan of each library. Watch state
(played, play count, resume position), favourites, ratings, chosen audio and subtitle tracks,
playlists and collections are carried over to the new items, for every user. Metadata, images and
trickplay are made again from the files. **Turn Full mode off** works the same way in reverse.

**What happens to your folders.** Nothing. For each folder of the library, the plugin creates a
*view*: a second path that shows the same folder, with every archive shown as a folder. The
library is then pointed at the view instead of the real folder (you can see this in the
library's settings).
- **The real folder is never covered, locked or changed.** Your downloader, file share or anyone
  else can keep adding, renaming and removing files there while Jellyfin runs. Changes show in
  the view at once, and in the library as soon as Jellyfin notices them: at once with real-time
  monitoring on, otherwise at the next scan.
- **Ordinary files pass through the view.** Jellyfin reads and writes them exactly as before:
  deleting an item from Jellyfin deletes the file, and saving NFO files or artwork next to the
  media works as before.
- **Archives are read-only.** An archive, the pieces of a split set, and everything inside them
  cannot be changed, deleted, renamed or moved through the view. Neither can a folder that holds
  an archive. Jellyfin still shows "Delete" for these items (it cannot know); choosing it fails
  with an error, exactly as it does for a read-only file without the plugin, and nothing is
  removed. Recovery and checksum files (`.par2`, `.rev`, `.sfv`) count as part of the archive
  only in a folder that holds one.
- **Names that differ only in case** (`Folder.jpg` and `folder.jpg`) are two files, as on Linux.

**Where the views live.** Under Jellyfin's data folder: `<data>/archive-folders/views/<code>/<folder
name>`, for example `/var/lib/jellyfin/data/archive-folders/views/1f0c2b7e9a44/Movies`. The code
comes from the real folder's path, and the folder keeps its own name. A view's path never
changes: it survives restarts, reboots, container restarts, plugin upgrades and port changes, so
item ids, metadata, images and watch state are kept. Moving the real folder somewhere else makes it
a new folder, as it would be without the plugin. **Views take no disk space**: on disk there is one
empty folder per view. The advanced setting **Folder for Full mode views** moves the root; leave it
empty unless you have a reason. It must be a full path to a folder the server's user can create
folders in, apart from every library folder (not one of them, not inside one, not around one), and
it can only change while no library is in Full mode; the server refuses anything else and says why.
Uninstalling removes the folder only if the plugin created it.

**The views folder is Jellyfin's own.** `<data>/archive-folders/views` is not a copy of anything:
each folder in it shows one of your library folders, computed on demand. While Jellyfin runs, only
Jellyfin can change anything through a view, and only Jellyfin and the programs it starts (ffmpeg,
ffprobe) can open a file in one. Every other program, even one running as the same user, can list
the folders but gets "permission denied" when it opens, deletes, renames or writes anything, so a
backup job or a clean-up script that walks Jellyfin's data folder neither copies nor deletes your
media through it. **Exclude `<data>/archive-folders/views` from backups and file indexers** (back
up the real folders instead), and do not change anything in it by hand. **While a view is down**
(Jellyfin stopped or crashed, FUSE not working, the plugin deleted by hand) its path is a plain link
to the real folder, with none of this protection: a tool that follows links then reaches your real
files. Most backup and delete tools do not follow links unless told to (`rm -r`, `rsync` without
`-L`, `tar` without `-h`), but the exclusion is what keeps you safe.
This is a guard against accidents, not a security boundary: any program of the same user can open
the real folders directly.

**Links.** Symbolic links in your folders work in the view as they do in the folder: a linked
file or folder shows under its own name and plays, archives behind a link are shown as folders,
and deleting a linked item from Jellyfin removes the link, not what it points to. A link named
like an archive (`Film (2008).zip` pointing elsewhere) is read as that archive. Nothing reached
through a link that is an archive, or part of one, can be changed.

**When the view is not there.** This covers Jellyfin stopped, Jellyfin crashed, FUSE not working,
and the plugin deleted by hand. In each case a link to the real folder stands at the view's path,
so Jellyfin still lists and plays your ordinary files at the same paths with the same items.
- **Crash:** one small watchdog process (one for all views) puts the links back within a few
  seconds. More under [Crashes and power cuts](#crashes-and-power-cuts).
- **FUSE stops working:** the settings page and the log show an error, and library scans are
  cancelled until the views are back. A scan without the views would remove the archive items and
  their playlist entries.

**Disabling or uninstalling** the plugin points every library in Full mode back at its real folder,
and removes the views. If you disable the plugin and enable it again, those libraries go back into
Full mode with the same views, ids and watch state.

**When a real folder cannot be reached** at the moment a library leaves Full mode (a network share
that is down, a drive that is not mounted: the folder is missing, or an empty mount point), that
folder stays in the library as it is: with its view, its items and their watch state. The library's
other folders switch. The settings page and the log say what is wrong.
- After **Turn Full mode off**: turn it off again once the folder is back. With **Basic mode for
  every library** the plugin tries again every ten minutes by itself.
- After **disabling**: a link to the real folder stands at the view's path, so its ordinary files are
  back as soon as the folder is. Enabling the plugin again brings the archives back too.
- After **uninstalling**: the same link stays. To finish by hand, add the real folder to the library
  in Dashboard > Libraries, scan, then remove the old path (`.../archive-folders/views/...`) there
  and delete what is left of the `archive-folders` folder.

**Show archives in place (advanced, off).** Instead of a separate path, the view can be put on the
real folder itself, so the library is not repointed. While Jellyfin runs, that folder is then
locked: every other program and user sees the read-only view instead of your files. It needs write
access to the folder. Playlist entries of items inside archives are not carried over when you
switch a library in place. Leave it off unless you know you want it.

**Status:** Full mode is tested on Linux with FUSE 3.14 and Jellyfin 12.4, with the same
acceptance suite as Basic mode plus the separate-view test (T21). Known gaps are in
docs/REPORT.md. What to expect:
- **Speed:** a view reads a large ordinary file sequentially at about 215 MB/s, where reading it
  directly gives about 750-800 MB/s. That is far more than playback needs, but downloads and
  copies of big files out of a Full library are slower than from a plain one.
- **Switching takes time:** turning Full mode on costs about one scan of each library, once,
  and turning it off does the same work back. For example, 94 small libraries took under 4
  minutes, and 1600 films took under 3.
- **Resources:** one small helper process (the watchdog) for any number of views. Jellyfin
  itself uses a few more threads for each view.
- **Deleted by hand:** if you delete the plugin's folder by hand instead of uninstalling, the
  libraries still point at the views, where the links keep everything playable. Point them back
  at the real folders yourself in the library settings, or reinstall and uninstall the plugin.

### Basic mode (the default, everywhere)

In Basic mode (always on Windows, macOS and systems without FUSE, and the default everywhere) the
plugin serves archive contents itself. Almost
everything is the same as for a folder: the same items, names, seasons and episodes, albums and
artists, metadata, subtitles, artwork, NFO files, chapter images and trickplay, playback,
transcoding and seeking, and watch state. There are three differences:

1. **No Download** for items inside archives. Jellyfin can only send real files there. This
   matters more than a missing button: Jellyfin's web app also uses Download to show a photo
   full screen and to open books, PDFs and comics. The **download tweak** (settings page, Tweaks,
   off by default) lets the plugin answer those requests for items inside archives, after
   Jellyfin's own permission checks; the README explains what it changes. Films and songs still
   show no Download button.
2. **Other devices stream through the server.** Apps that would normally read the file directly
   (direct play from a network share) receive it through the server instead. Playback still
   works; it just goes through Jellyfin.
3. **If you delete the plugin's files by hand** instead of uninstalling it from the Dashboard,
   the archive items stay in your libraries and can no longer be played. To remove them,
   reinstall the plugin and then uninstall it from Dashboard > Plugins. Uninstalling from the
   Dashboard always removes everything the plugin added.

Testing every library type for 0.1.1 found more differences than the three above. In Basic mode,
for items inside archives: photos have no date taken, camera or size; epub books have no author,
description or date; there are no lyrics; trailers, extras, theme songs and theme videos are
missing; albums split into `CD1`/`CD2` folders get an extra folder level; and separate subtitle
and audio files need Jellyfin's own ffmpeg build. In both modes, several versions of one film are
not grouped. Full mode has none of the other gaps. The README's "What works where" table has the
details, and [the 0.1.1 test report](REPORT_0.1.1.md) the evidence.

Also in Basic mode:

- Items inside archives cannot be deleted from Jellyfin (archives are never modified).
- Trickplay images and artwork copies of archive items are kept in Jellyfin's metadata folder,
  never next to the archive, even if a library is set to save them with the media.
- Each feature the plugin re-creates for archive items (trickplay, artwork, NFO, subtitles, audio
  tags, episode numbers, music folders, images) runs on its own: if one of them stops working with
  a future Jellyfin version, that one feature switches itself off with a warning on the settings
  page, and everything else, playback first, keeps working. A single file ffmpeg cannot read (a
  damaged video, or a file inside an archive that is not media) does not count: that item just
  gets no screen grab, cover or trickplay, with a warning in the log, as with plain files.
- **The local listener.** To hand archive contents to Jellyfin's own ffmpeg, the plugin runs a
  small web listener of its own:
  - It listens on **127.0.0.1 only**: other computers, and other network interfaces of this one,
    cannot reach it.
  - Every request must carry a **secret token** (random, chosen once, stored in the plugin's
    settings). Requests without it, or with a wrong one, are refused.
  - On Linux it also checks **which program is asking**: only Jellyfin itself and the ffmpeg and
    ffprobe it starts are served. Every other program on the machine is refused, even with the
    right token. (Linux shows a program which process holds the other end of a local connection
    in `/proc`; no special rights are needed.) If that cannot be determined, the token alone
    decides and the log says so once. On Windows and macOS the token alone decides.
  - It answers only **GET and HEAD** (with byte ranges), and only for files inside archives that lie
    in your configured library folders. It never writes anything, never connects anywhere, and
    nothing leaves the machine.
  - The port is chosen once and kept, so changing Jellyfin's own port or base URL needs no rescan.
    If another program has taken the port when Jellyfin starts, archive items cannot play. The log
    and the settings page then say so. The plugin does not quietly switch to another port, because
    that would re-create every archive item. Free the port and restart Jellyfin, or pick another one
    on the settings page: the listener moves at once, and a library scan, which starts by itself,
    makes the archive items again at the new port. Watch state, favourites, resume positions and
    playlists are carried over.
  - It stops when the plugin is disabled (within half a minute) or uninstalled.
  - The plugin never writes the token to the log. **Jellyfin itself does log item paths** (for
    example ffmpeg command lines), and those contain the token. **Treat Jellyfin's logs as private:**
    do not post them publicly without removing the token. A token from a log is useless from another
    computer, and on Linux useless to other programs on the same one, but it is still a secret.
  - **Replace the secret token** on the settings page makes a new one. The old one stops working at
    once, and so does whatever plays from an archive in Basic mode at that moment. A library scan
    starts and makes the archive items again at the new address, watch state and lists included.

### Forcing Basic mode

**Mode for all libraries: Basic mode for every library** on the settings page switches every
library in Full mode (even partly) back to Basic mode and stops Full mode from being offered. The page asks you to confirm first. The plugin never
switches a library on its own otherwise (apart from "Full mode for every library", which you
chose): if FUSE stops working, it reports an error instead.

## Crashes and power cuts
There is nothing to do: the next start of Jellyfin puts things right.
- **Your archives** are only ever read. Nothing that stops Jellyfin can damage them.
- **Views** come up again with the same items, ids and watch state. Without FUSE, links to the real
  folders stand in their place.
- **A library that was being switched** between the modes (or the plugin being uninstalled) at that
  moment: the switch is finished after the start, or, if FUSE is gone, taken back. Until then,
  usually for less than a minute, films can be listed twice. The same goes for a restart in the
  middle of a switch.
- **A drive or network share that comes up later than Jellyfin:** its films are back within about a
  minute of the drive, without a restart. Library scans do not remove its items in the meantime.
- **The plugin's settings** are always one whole version, the old or the new one.
- **A library scan that archive items were waiting for** (after a new port or token) is started again.

Two rare cases need a hand:
- **Jellyfin does not start and says its port ("address") is in use, after it was killed by force**
  while it was reading through a view. The dead process is waiting for an answer from its own view.
  The watchdog ends that within seconds, but it cannot when it was killed too (systemd does that
  when a stop takes too long; so does stopping a container), or in a container where Jellyfin does
  not run as root. Restart the machine that runs Jellyfin. Or run this there as root, which ends
  every FUSE mount on the machine, those of other programs too:
  `for c in /sys/fs/fuse/connections/*/abort; do echo 1 > $c; done`
- **The power went within moments of disabling the plugin**, before its libraries were back at their
  real folders. Their items are listed but do not play. Enable the plugin, restart Jellyfin, and
  disable it again.

## Settings

Every setting is explained on the page itself. In more detail:

- **Archives inside archives**: on by default, up to 8 levels deep (the archive in your library is
  level 1). Off, or deeper than the limit: inner archives are ignored, with a warning.
- **Artwork files inside archives** (Basic mode, on by default): posters, fan art and other image files
  inside archives are used like the same files in a folder. Jellyfin needs them as files, so they
  are copied into the item's metadata folder (never media, only images). Any single image over 10 MB
  is skipped with a warning. The settings page shows how much disk the copies use. Turning the
  setting off deletes the copies at the next restart; uninstalling deletes them too.
- **Loopback port** (Basic mode): see "The local listener" above. The listener runs only while some
  library is in Basic mode.
- **Full mode, Show archives in place, Folder for Full mode views**: see "Full mode" above.
- **Memory for reading compressed archives** (default 256 MB across all streams). When it is reached, old
  seek points are dropped and seeking in compressed archives gets slower; nothing is written to disk.
- **Formats** (both modes): a switch for each format. With one switched off, those archives are left
  alone and what is in them leaves the libraries at the next scan; switched on again, it comes back.
  A format this server cannot read says why. 7z (LZMA), RAR, xz and zstd decoding
  use the SharpCompress library that ships with Jellyfin. If the decoder a format needs is missing,
  that whole format is skipped with a warning naming the decoder, and its archives are left alone
  and not shown. 7z depends on LZMA even for uncompressed archives, because 7z compresses its own
  index with it.
- **Features of Basic mode**: a switch for each thing the plugin does for items inside archives in
  Basic mode, with a line on what is missing without it. In Full mode Jellyfin does these things
  itself.
- **Loopback port, Replace the secret token**: see "The local listener" above.

The server checks settings before it saves them. If one is refused, nothing is saved and the page
says why.

### Without the settings page

Everything the page does goes through Jellyfin's web API, with an administrator's login or API key:

| What | Call |
|---|---|
| Read the settings | `GET /Plugins/5beb5bdc-8eab-4c7b-af95-22a14a9763f4/Configuration` |
| Save the settings | `POST` to the same address, with the whole document as read, changed. Answers 400 if one is refused; the reason is in Jellyfin's log |
| Check settings without saving | `POST /ArchiveFolders/CheckSettings` with the same document. Answers a list of problems, empty if there are none |
| State of modes, views, formats, features, warnings | `GET /ArchiveFolders/Status` |
| Switch libraries | `POST /ArchiveFolders/FullMode` with `{"Libraries": ["Films"], "Full": true, "InPlace": false}`; an empty list means every library |
| Replace the secret token | `POST /ArchiveFolders/Token` |

Names in the settings document: `FullModeForAll` and `ForceBasicMode` (mode for all libraries),
`NestedArchives`, `MaxDepth` (1 to 64), `MemoryCapMb` (16 to 16384), `UseArchiveArtwork`,
`DownloadTweak`, `LoopbackPort` (1 to 65535), `ViewsRoot`, and two lists of what is switched off:
- `DisabledFormats`: `zip`, `tar`, `7z`, `rar`, `tar.gzip`, `gzip`, `tar.bzip2`, `bzip2`, `tar.xz`,
  `xz`, `tar.zstd`, `zstd`.
- `DisabledFeatures`: `Music artist and album folders`, `Episode numbers`, `Audio tags`,
  `External subtitles and audio`, `Embedded images and screen grabs`, `Local artwork`,
  `NFO metadata`, `Trickplay`, `Memory return after bursts`.

The other values are the plugin's own records. What a caller sends for them is ignored.

## What is skipped, with a warning in the log and on the settings page

Password-protected, corrupt, truncated or empty archives; decompression bombs (archives whose
files expand to more than 100 times their size and over 64 MB in total; real media hardly
compresses); incomplete split sets (the warning names
the missing piece); archives nested deeper than the limit; entries with unsafe names (`..`,
absolute paths) and symbolic links. Recovery and checksum files (`.par2`, `.sfv`, `.rev`) are
ignored. Comic and e-book archives (`.cbz`, `.cbr`, `.epub`...) and disc images (`.iso`) are left
to Jellyfin as they are. If a real folder `Name` sits next to `Name.zip`, the folder wins.

## Speed of the formats

Stored archives (zip, rar or 7z without compression, plain tar) and zip, gz and zstd play and seek
as fast as folders. A few compressed formats are slower, because they can only be decoded from
certain points and the plugin never writes decoded data to disk. Measured with one 387 MB video
(medians of three runs; details in docs/BENCHMARKS.md):

| Archive | Time to start | Seeking |
|---|---|---|
| tar.bz2 | **about 25 s** (the whole file is decoded once to list it) | about 0.1-0.2 s |
| tar.xz made with several threads (`xz -T`, pixz) | 0.2 s | about 0.1 s |
| tar.xz made with one thread (plain `xz`) | **about 6-10 s** | up to several seconds, growing with the file |
| 7z (LZMA2) made with several threads | 0.1 s | **up to about 4 s**: a seek restarts at the last restart point 7-Zip wrote before it, every 128 MB here |
| 7z made with one thread, compressed RAR | 0.1-0.2 s | grows with the distance from the start: several seconds for a film, tens of seconds near the end of a 4 GB film |

For large films, stored archives or zip/gz are the comfortable choice. Video hardly compresses, so
compression saves almost nothing on films anyway.

## Memory

The plugin's own decoders stay under the memory cap (256 MB by default). Jellyfin itself uses more
memory while it scans archives and makes images and trickplay for archive items than for the same
files in folders. In the test suite's large library (63 libraries), the peak was 684 MB higher
than for a plain library of the same shape in Basic mode (1381 MB against 697 MB) and 477 MB higher
in Full mode (1135 MB against 658 MB), in the latest test run; runs 11 to 14 gave 357-503 MB
(docs/REPORT.md). The plugin makes those images
one item at a time and hands freed memory back to the system after each burst.

**Optional tip (Linux):** setting the environment variable `MALLOC_ARENA_MAX=2` for the Jellyfin
service makes the system allocator keep fewer per-thread pools. Measured in the same test: it did
**not** lower the peak (1265 MB with it, 1195 MB without), but after the scan Jellyfin held about
230 MB less (650 MB against 877 MB). It is a setting of the server, not of the plugin; for systemd,
add `Environment=MALLOC_ARENA_MAX=2` in `systemctl edit jellyfin`; for Docker,
`-e MALLOC_ARENA_MAX=2`. The plugin works the same without it.
