# Archive Folders: user guide

Archive Folders lets your Jellyfin libraries contain archives (zip, rar, 7z, tar, gz, bz2, xz, zst,
split sets such as `.part1.rar` or `.7z.001`, and archives inside archives). Each archive shows up
as the folder or file it contains: a `Movie (2008).zip` holding `Movie (2008).mkv` and a poster
appears exactly as a `Movie (2008)` folder would. Nothing is ever unpacked to disk, and your
archives are never changed.

## The two modes

The plugin works in one of two modes. It picks the mode by itself the first time it starts, keeps
it, and shows which one it uses, and why, at the top of its settings page
(Dashboard > Plugins > Archive Folders).

### Full mode (Linux with FUSE)

If the server runs on Linux and FUSE is available (the `fuse3` package, `/dev/fuse`, and the
`fusermount3` helper), the plugin shows Jellyfin each archive as an ordinary read-only folder.
Jellyfin then treats archive contents exactly like any other files: downloads, direct play on every
device, subtitles, artwork, NFO files, trickplay and everything else work as they do for folders.

In Docker you need to pass FUSE into the container: `--device /dev/fuse --cap-add SYS_ADMIN`, and
on hosts with AppArmor also `--security-opt apparmor:unconfined` (or a profile that allows mounting).
On SELinux hosts the archive view is labelled `fusefs_t`; a confined Jellyfin may need the boolean
`use_fusefs_home_dirs` or a local policy that allows reading `fusefs_t`. The plugin never asks for
root and never mounts anything as root; it uses the system's unprivileged FUSE helper only.

Where it can, the plugin puts the view on each library folder itself, so library settings do not
change. The view is in place before the first scan after Jellyfin starts, and it is removed when
Jellyfin stops, when the plugin is disabled or uninstalled, and when Jellyfin crashes (a small
watchdog process unmounts it within a few seconds).

What a view in place means while Jellyfin runs: **that folder's path shows the view, read-only,
and only to the user Jellyfin runs as.** Other programs and users (a downloader, a file share, root)
that use the same path see the view's mount point, not your files. Your real files are untouched
underneath, and they are back as soon as Jellyfin stops. If something else must write into a
library folder while Jellyfin runs, use the separate path described next for that folder.

The FUSE helper only mounts on a folder that Jellyfin's user may write to. On read-only media (or
a folder Jellyfin's user may not write to), the plugin instead mounts the view at a path of its
own, under Jellyfin's data folder. The settings page shows that path for each such folder, with
the one-time step: **in the library's settings, replace the folder with the path shown.** If you
uninstall the plugin later, point the library back at the original folder. Nothing is lost while
it points at an empty path: Jellyfin keeps watch state and favourites by item, and they return
when the items do.

If a view cannot be mounted (FUSE broke, for example), a library scan would see the raw archives,
remove the archive items, and lose their playlist entries. So the plugin **cancels library scans
until the views are up again**, and the log and the settings page say why. Fix FUSE, or choose
"Always use Basic mode", to scan again. If FUSE disappears while Jellyfin is running, the views
stay behind dead until the next start, and scans in that time change nothing.

**Status:** Full mode is tested on Linux with FUSE 3.14 (Jellyfin 12.4), with the same acceptance
suite as Basic mode. Two known gaps (details in docs/REPORT.md):
- If you delete the plugin's folder by hand instead of uninstalling it, Jellyfin removes the
  archive items at its next scan and leaves a few empty folders in its own data folder. Jellyfin
  does the same whenever a library folder disappears. Uninstall from the Dashboard does not leave
  them.
- Jellyfin uses more memory while it scans a large library of archives (see "Memory" below).

### Basic mode (everywhere else)

Without FUSE (Windows, macOS, most containers), the plugin serves archive contents itself. Almost
everything is the same as for a folder: the same items, names, seasons and episodes, albums and
artists, metadata, subtitles, artwork, NFO files, chapter images and trickplay, playback,
transcoding and seeking, and watch state. There are three differences:

1. **No Download** for items inside archives. The Download button is not offered for them.
2. **Other devices stream through the server.** Apps that would normally read the file directly
   (direct play from a network share) receive it through the server instead. Playback still
   works; it just goes through Jellyfin.
3. **If you delete the plugin's files by hand** instead of uninstalling it from the Dashboard,
   the archive items stay in your libraries and can no longer be played. To remove them,
   reinstall the plugin and then uninstall it from Dashboard > Plugins. Uninstalling from the
   Dashboard always removes everything the plugin added.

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
    that would re-create every archive item. Free the port, or pick another one on the settings page
    (archive items are then re-created at the next restart and scan), and restart Jellyfin.
  - It stops when the plugin is disabled (within half a minute) or uninstalled.
  - The plugin never writes the token to the log. **Jellyfin itself does log item paths** (for
    example ffmpeg command lines), and those contain the token. **Treat Jellyfin's logs as private:**
    do not post them publicly without removing the token. A token from a log is useless from another
    computer, and on Linux useless to other programs on the same one, but it is still a secret.

### Choosing the mode yourself

The settings page has **Always use Basic mode**. Changing the mode re-creates every archive item
after the next restart, so the page asks you to confirm first; watch state of items that have no
online ids may be lost when that happens. The plugin never switches mode on its own: if Full mode
was chosen and FUSE later stops working, it reports an error instead.

## Settings

- **Archives inside archives**: on by default, up to 8 levels deep.
- **Use artwork found inside archives** (on by default): posters, fan art and other image files
  inside archives are used like the same files in a folder. Jellyfin needs them as files, so they
  are copied into the item's metadata folder (never media, only images). Any single image over 10 MB
  is skipped with a warning. The settings page shows how much disk the copies use. Turning the
  setting off deletes the copies at the next restart; uninstalling deletes them too.
- **Loopback port** (Basic mode): see "The local listener" above.
- **Memory cap** for decompression (default 256 MB across all streams). When it is reached, old
  seek points are dropped and seeking in compressed archives gets slower; nothing is written to disk.
- **Formats**: each format shows whether it is available. 7z (LZMA), RAR, xz and zstd decoding
  use the SharpCompress library that ships with Jellyfin. If the decoder a format needs is missing,
  that whole format is skipped with a warning naming the decoder, and its archives are left alone
  and not shown. 7z depends on LZMA even for uncompressed archives, because 7z compresses its own
  index with it.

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
