# Archive Folders for Jellyfin

![Archive Folders](images/logo.png)

*Your archives, pretending to be folders. Convincingly.*

Got a media library where half the files are zipped, rarred or tarred, and no
wish to unpack any of them? Same here. This plugin lets Jellyfin look inside
archives as if they were ordinary folders. A `Movie (2008).zip` holding
`Movie (2008).mkv` shows up as the movie. You press play. It plays.

Two promises:

- **Nothing is unpacked to disk.** Saving space is the whole point.
- **Your archives are never changed.** Not renamed, not rewritten, not
  touched. They get read, and that is all.

Why does this exist? Mostly because it seemed like it should, and nobody
stopped us.

## Before you get excited

> **This is version 0.1.1, and it has lived a sheltered life.**
> It has been tested in a sandbox, on Jellyfin 12.4 on x86-64 Linux, with
> generated test media for every kind of Jellyfin library and a third-party
> collection of test archives. It has
> never met a real server with a real library, and it has never been run on
> Windows or macOS at all. Please try it on a copy of your setup first, keep
> backups, and tell us how it went.

## What it understands

| | |
|---|---|
| Formats | zip, RAR 4 and 5, 7z, tar, tar.gz, tar.bz2, tar.xz, tar.zst, and single `.gz` `.bz2` `.xz` `.zst` files |
| Split sets | `.part1.rar`, `.rar`+`.r00`, `.z01`+`.zip`, `.7z.001`, and any file cut into `.001` `.002` pieces |
| Russian dolls | archives inside archives, up to 8 levels deep (you can turn this off) |
| Politely skipped, with a warning | password-protected, damaged or incomplete archives |
| Not supported | 7z with BCJ/Delta filters, PPMd or bzip2; zip methods other than store and deflate |
| Left to Jellyfin | comic and e-book archives (`.cbz`, `.cbr`, `.epub`...) and `.iso` |

## What works where

Films, shows and music were tested most. Version 0.1.1 also checked every
other kind of Jellyfin library, comparing each archive with the same files in
a plain folder. Full mode is the one that behaves like a real folder in almost
every way; Basic mode covers the essentials.

| | Basic | Full |
|---|---|---|
| Films, shows, music: playback, transcoding, subtitles, chapters, artwork, NFO | yes | yes |
| Other formats: avi, ts, webm, mov, wmv, ogv, mp3, m4a, ogg, opus, wav, alac | yes | yes |
| Separate subtitle and audio files (`.srt`, `.ass`, `.vtt`, `.mka`...) | yes, with Jellyfin's own ffmpeg ([why](#the-fine-print)) | yes |
| Audiobooks, chapters included | yes | yes |
| Music videos | yes, but the album from an NFO file is not read | yes |
| Opening photos full screen (thumbnails always work) | with the [download tweak](#tweaks) | yes |
| Photo details: date taken, camera, size | no | yes |
| Reading books, comics and PDFs | with the [download tweak](#tweaks) | yes |
| Book details from an epub (author, description, date) | no | yes |
| Lyrics (`.lrc`, `.txt` or embedded) | no | yes |
| Trailers, extras, theme songs and theme videos | no | yes |
| Albums split into `CD1`, `CD2` folders | shown with an extra folder level | yes |
| Several versions of one film (`- 1080p`, `- 720p`) | not grouped | not grouped |
| DVD or Blu-ray folder rips, picture subtitles (PGS, VobSub), `.strm` files | not tested | not tested |

## What you need

- Jellyfin **12.4**.
- For Basic mode: nothing else.
- For Full mode: x86-64 Linux with FUSE 3 (the `fuse3` package and
  `/dev/fuse`). In Docker, the container needs
  `--device /dev/fuse --cap-add SYS_ADMIN`. That is a generous permission to
  hand a container, so only do it if you are comfortable with that.

## Installing

1. In Jellyfin, open Dashboard > Plugins and add this repository:
   `https://raw.githubusercontent.com/break-everything-dev/jellyfin-plugin-archive-folders/main/manifest.json`
2. Install **Archive Folders** from the catalogue and restart Jellyfin.
3. Scan your libraries.

Prefer doing it by hand? Download the zip from the Releases page, unpack it
into a folder inside Jellyfin's `plugins` directory, and restart.

Right after installing, every library is in Basic mode and none of your
settings have been changed. The plugin does not rearrange your furniture.

## Two modes: Basic and Full

| | Basic (the default) | Full (you switch it on) |
|---|---|---|
| Works on | everything Jellyfin runs on (tested on Linux only) | x86-64 Linux with FUSE |
| How | the plugin hands archive contents to Jellyfin itself | each archive appears as a real read-only folder, in a *view* of your library folder |
| Download button | not available for items inside archives (the [download tweak](#tweaks) makes photos and books open) | works |
| Other devices | stream through the server | play as from any folder |
| Your library settings | untouched | the library is pointed at the view, and pointed back when you turn Full mode off, disable or uninstall |
| Your real folder | untouched | untouched and never locked; changes in it show up in the view |

Switching a library between modes re-creates its items once, which takes
about as long as a scan. Watch state, favourites, ratings and playlists come
along for the ride.

A view takes no disk space. It lives under Jellyfin's data folder, in
`archive-folders/views`. Leave that folder out of your backups, and please
do not delete it while Jellyfin is running.

## Settings

Everything is on Dashboard > Plugins > Archive Folders.

- **Mode for all libraries**: choose per library, Full mode for every
  library, or Basic mode for every library. "Full mode for every library"
  also switches libraries and library folders you add later, within a
  minute. Handy, because a library left in Basic mode next to Full-mode
  ones is where the oddities live (see the fine print).
- **Tweaks**: opt-in changes that bend a rule. There is one so far, see
  [Tweaks](#tweaks).
- **Archives inside archives**: on or off, and how deep to go (default 8).
- **Formats**: any format can be switched off.
- **Memory limit for decompression** (default 256 MB).
- **Use artwork found inside archives** (default on). In Basic mode these
  images are copied into Jellyfin's metadata folder. That is the one place
  the plugin uses disk, and the page tells you how much.
- **Features** (Basic mode): trickplay, artwork, NFO, subtitles and friends
  can be switched off one by one. If one of them stops working with a future
  Jellyfin version, it switches itself off and says so. Playback carries on.
- **Advanced**: where Full-mode views live, and "show archives in place",
  which puts the view on top of your real folder and locks that folder for
  every other program while Jellyfin runs. These two are behind the
  "are you sure?" door for a reason.

## Tweaks

A tweak fixes a real annoyance, but does it by stepping a little further into
Jellyfin than the rest of the plugin does. So tweaks are off until you turn
them on, on the settings page under **Tweaks**.

### Open photos and books inside archives (Basic mode)

**The problem.** Jellyfin's Download feature can only send real files from
disk. In Basic mode, things inside an archive are not files on disk (that is
the whole point), so Download answers "not found". That would only mean a
missing Download button, except that Jellyfin's web app also uses Download to
show a photo full screen and to open books, PDFs and comics. Without the
tweak, archived photos show a broken-image icon when you open them, and
archived books will not open.

**What the tweak does.** Jellyfin answers the Download request first, as
always, with all its usual checks. Only when it says "can't send this" for
something inside an archive does the plugin step in. It checks again, with
Jellyfin's own rules, that the person may see and download the item, then
sends the original file straight out of the archive. Nothing is unpacked to
disk.

**What it changes, and what it does not.**
- Photos open, books, PDFs and comics can be read, and the Download button
  works for photos.
- Films and songs still show no Download button in Basic mode. Jellyfin
  decides that from the kind of item, and the tweak leaves it alone.
- Ordinary files and Full mode are never touched.
- Permissions work exactly as for plain files: someone without download
  rights is refused, and someone who cannot see the library gets "not
  found".
- Downloads of books from archives do not show up in Jellyfin's activity
  log.

**The small print.** This is the only place where the plugin adds to one of
Jellyfin's own answers instead of only adding things of its own. It does that
through a standard hook that the web framework under Jellyfin offers to every
add-on: no patching, no poking at Jellyfin's insides. If a future Jellyfin
changes how Download works, the most likely result is that the tweak quietly
stops doing anything, and archived photos and books in Basic mode stop
opening again, as before. Nothing else depends on it. Full mode does not need
it at all.

## The fine print

Things you should know before trusting it with movie night:

- **Big compressed files can be slow.** There is no disk cache, on purpose.
  Archives stored without compression start and seek instantly. Compressed
  ones make you wait: on one 387 MB test video, tar.bz2 took 25 seconds to
  start, seeking backwards in 7z took up to 4 seconds, and single-threaded
  tar.xz took 6 to 10 seconds to start. Video barely compresses anyway, so
  storing it uncompressed costs you almost nothing and saves the wait.
- **It likes memory.** While reading compressed archives, the server used
  roughly 0.5 to 0.7 GB more than with plain folders in testing. It did not
  grow with library size.
- **Scans are a touch slower** (about 4% in testing), even for libraries
  with no archives in them.
- **You cannot delete archive items from Jellyfin.** Archives are never
  changed, so the attempt fails. In Full mode Jellyfin reports it as an
  error, which is Jellyfin's way of agreeing with us.
- **Basic mode** runs a small listener on `127.0.0.1` so that Jellyfin's
  ffmpeg can read archive contents. It is protected by a secret token, and
  Jellyfin writes that token into its own logs. Treat your server logs as
  private.
- **Full mode** reads through a view at about a quarter of direct speed.
  That was still over 200 MB/s in testing, which is far more than playback
  needs. A change in the real folder can take up to a second to show in the
  view. Only Jellyfin and the programs it starts can read or change files
  through a view. That guards against accidents; it is not a security
  boundary.
- **Jellyfin's own ffmpeg, please.** Jellyfin ships its own build of ffmpeg
  (the official Docker image and packages all use it). With a plain ffmpeg
  from a Linux distribution, Basic mode cannot read separate subtitle and
  audio files for archive items: one check fails and the plugin switches
  that feature off for all of them, as it is designed to. The settings page
  shows it under Features.
- **One folder, two libraries.** The mode belongs to a library, not to a
  folder. If the same folder (or a folder inside it) is in two libraries and
  only one of them is in Full mode, both modes read the same archives, and
  switching one library briefly hides the archive items of the other until
  its next scan. "Full mode for every library" avoids this.
- **Symbolic links, odd file names and unusual archives** are covered by
  tests, but only by tests. Real libraries are stranger than test libraries.
  Expect a rough edge or two.

## Changing your mind

Uninstall it from Dashboard > Plugins and restart. That removes the archive
items, points any Full-mode library back at its real folder, and leaves
nothing behind. No hard feelings.

If you delete the plugin's files by hand instead, reinstall it and then
uninstall it from the Dashboard to tidy up. Until then, Basic-mode archive
items stay listed but will not play, and Full-mode libraries keep working
for ordinary files through a link left at each view's path.

## Who made this

The code was written by an AI coding agent (Claude Code) working from a
written specification inside a sandbox, with a human supplying the idea, the
rules and the occasional raised eyebrow. It is checked by an automated test
suite that compares archive libraries with the same content in plain folders,
in both modes. Part of the code was reviewed by a second AI session. No
person has audited it line by line, so please read "Before you get excited"
one more time.

One thing we are quite strict about: every test run starts and ends by
checking that no archive was modified. Content, size, permissions and
timestamps all have to match.

Version 0.1.1 (photos and books in Basic mode, one switch for all libraries, the logo, and a
test of every Jellyfin library type) was written by Claude in a chat with the owner, outside the
original sandbox, and checked with the same acceptance suite plus new tests. The
[0.1.1 test report](docs/REPORT_0.1.1.md) lists what passed and, first, what did not.

The full history is in this repository, wrong turns included. If you want
the long version, there is a [user guide](docs/USER_GUIDE.md), a
[test report](docs/REPORT.md), the [design decisions](docs/adr/) and a list
of [dependencies and licences](docs/DEPENDENCIES.md).

## Found a bug?

Quite possibly. Open an issue and tell us what you tried, what you expected
and what happened instead. The archive type and your Jellyfin version help a
lot.

## Licence

GNU General Public License v3.0 only. See [LICENSE](LICENSE).
