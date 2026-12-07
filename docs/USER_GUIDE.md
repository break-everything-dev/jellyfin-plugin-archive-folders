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

The view is mounted over each library folder itself, so library settings do not change. The FUSE
helper only mounts where the user Jellyfin runs as may write. If it refuses, the settings page
names the folder and what to do (for example `chown jellyfin <folder>`, then restart Jellyfin).

**Status:** Full mode has not been run yet. The build environment had no FUSE. Its filesystem
layer is tested without a mount against every test archive; the mount itself is untested.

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
  page, and everything else, playback first, keeps working.
- **The local listener.** To hand archive contents to Jellyfin's own ffmpeg, the plugin runs a
  small web listener of its own:
  - It listens on **127.0.0.1 only**: other computers, and other network interfaces of this one,
    cannot reach it.
  - Every request must carry a **secret token** (random, chosen once, stored in the plugin's
    settings). Requests without it, or with a wrong one, are refused.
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
    example ffmpeg command lines), and those contain the token. A token from a log is useless from
    another computer, but treat Jellyfin's logs as private.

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
