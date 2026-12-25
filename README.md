# Archive Folders for Jellyfin

![Archive Folders](images/logo.png)

*Your archives, pretending to be folders. Convincingly.*

Got a media library where half the files are zipped, rarred or tarred, and no
wish to unpack any of them? Same here. This plugin lets Jellyfin look inside
archives as if they were ordinary folders. A `Movie (2008).zip` holding
`Movie (2008).mkv` shows up as the movie. You press play. It plays.

Three promises:

- **No media is unpacked to disk.** Saving space is the whole point. (Small
  things like covers are copied, as Jellyfin does for any item;
  [here is the list](#what-it-adds-to-your-server).)
- **Your archives are never changed.** Not renamed, not rewritten, not
  touched. They get read, and that is all.
- **It keeps to itself.** No tracking, no phoning home, no accounts
  ([the details](#what-it-connects-to)).

Why does this exist? Mostly because it seemed like it should, and nobody
stopped us.

This is an independent project. It is not part of, affiliated with or
endorsed by the Jellyfin project, so please bring questions and complaints
here and not to them.

## Before you get excited

> **This is version 0.1.2, and it has lived a sheltered life.**
> It has been tested in a sandbox, on Jellyfin 12.4 on x86-64 Linux, with
> generated test media for every kind of Jellyfin library and a third-party
> collection of test archives. It has met very few real libraries so far, and
> it has never been run on Windows or macOS at all. Please try it on a copy of your setup first, keep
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

Films, shows and music were tested most. Every other kind of Jellyfin library
was checked too, comparing each archive with the same files in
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
  `--device /dev/fuse --cap-add SYS_ADMIN`, and on hosts with AppArmor
  (Ubuntu, Debian and friends) also `--security-opt apparmor:unconfined` or a
  profile that allows mounting. Those are generous permissions to hand a
  container, so only do it if you are comfortable with that. If Jellyfin does
  not run as root in the container, stop it in an orderly way and never by
  force: [why](docs/USER_GUIDE.md#crashes-and-power-cuts). Basic mode needs none
  of this.

## Installing

1. In Jellyfin, open Dashboard > Plugins and add this repository:
   `https://raw.githubusercontent.com/break-everything-dev/jellyfin-plugin-archive-folders/main/manifest.json`
2. Install **Archive Folders** from the catalogue and restart Jellyfin.
3. Scan your libraries.

Right after installing, every library is in Basic mode and none of your
settings have been changed. The plugin does not rearrange your furniture.

Prefer doing it by hand? Download the zip from the
[Releases page](https://github.com/break-everything-dev/jellyfin-plugin-archive-folders/releases),
unpack it into a folder inside Jellyfin's `plugins` directory, and restart.
You then update by hand too.

### Checking a download

Every release is built by [a workflow](.github/workflows/release.yaml) from
the commit of its tag, and comes with a `SHA256SUMS` file for the zip and the
two DLLs in it. Put it next to the zip:

```
sha256sum --check --ignore-missing SHA256SUMS
```

Trust nobody? Good. The build is repeatable: clone this repository from GitHub
(.NET puts the address into its build IDs, so a fork's differ), check out the
tag, run `scripts/package.sh` with its version and the .NET SDK named in the
release notes, and you get the same zip, byte for byte. Jellyfin's catalogue
does its own check with the MD5 in `manifest.json`, because that is what its
format asks for.

## What it connects to

**The plugin itself: nothing.** It makes no outbound connections and collects
nothing. In Basic mode it listens on `127.0.0.1`, for Jellyfin and its own
ffmpeg and nobody else.

**Jellyfin, on its behalf: GitHub**, if you install from the repository above.
Your server then fetches three things, and GitHub sees its address each time:

- the catalogue (`manifest.json`), whenever Jellyfin refreshes its plugin
  catalogue, for as long as the repository stays in your list;
- the plugin's logo, when the catalogue is refreshed, until it has a copy;
- the package, when you install or update. Jellyfin may update plugins on its
  own, depending on its settings.

Installing by hand avoids all three.

## What it adds to your server

No surprises, so here is the whole list.

In both modes:
- its settings file in Jellyfin's plugin configuration folder;
- a scheduled task, **Generate trickplay images inside archives**, every night
  at 03:00. It only makes something for libraries in Basic mode with Jellyfin's
  own trickplay option on. Move it or switch it off under Dashboard >
  Scheduled Tasks.

In Basic mode:
- a small listener on `127.0.0.1`, with a port of its own and a secret token;
- pictures for items inside archives, in Jellyfin's metadata folder: covers,
  screen grabs and trickplay tiles, as for any other item, plus copies of
  artwork files found inside archives. The settings page says how much the
  copies use;
- copies of NFO files, in Jellyfin's temporary folder, for the moment it takes
  to read them.

In Full mode:
- a views folder, `archive-folders/views` in Jellyfin's data folder, which
  takes no disk space, and a FUSE mount in it for each library folder;
- your libraries point at those views instead of the real folders (the
  Dashboard shows the paths);
- one tiny helper process (`/bin/sh`) for all views. If Jellyfin crashes, it
  unmounts them, so that Jellyfin can start again, and leaves links to your
  real folders, so ordinary files keep working;
- a small file in `archive-folders` while a library is being switched in place,
  gone when that is done;
- a rule: library scans are cancelled while a view is down or a library is
  switching. A scan at that moment would see bare archives and throw their
  items out.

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

If a real folder is unreachable when a library should switch back (the NAS is
asleep, the drive is on your desk), nothing is thrown away: the library keeps
that folder as it is, with its items, and the settings page says why. Switch
again when the folder is back.

A view takes no disk space. It lives under Jellyfin's data folder, in
`archive-folders/views`. Leave that folder out of your backups, and please
do not delete it while Jellyfin is running.

## Settings

Everything is on Dashboard > Plugins > Archive Folders, with an explanation
under every switch.

- **Mode for all libraries**: choose per library, Full mode for every
  library, or Basic mode for every library. "Full mode for every library"
  also switches libraries and library folders you add later, within a
  minute. Handy, because a library left in Basic mode next to Full-mode
  ones is where the oddities live (see the fine print).
- **Full mode, library by library**: tick libraries, press a button. The
  advanced option next to it, "show archives in place", puts the view on top
  of your real folder and locks that folder for every other program while
  Jellyfin runs. It asks "are you sure?" for a reason.
- **Archives inside archives**: on or off, and how deep to go (default 8).
- **Memory for reading compressed archives** (default 256 MB).
- **Formats**: a switch for each kind of archive. Switched off, those archives
  are left alone, and what is in them leaves the library at the next scan.
- **Features** (Basic mode): artwork, NFO, subtitles, trickplay and friends,
  one switch each. If one of them stops working with a future Jellyfin
  version, it switches itself off and says so. Playback carries on.
- **Tweaks**: opt-in changes that bend a rule. There is one so far, see
  [Tweaks](#tweaks).
- **Advanced**: the port of the local listener, a button to replace its secret
  token, and where Full-mode views live. A new port or token makes the archive
  items again with one scan; watch state, favourites and playlists stay.

The server checks what you save. A views folder in the middle of your media,
for example, is refused with the reason.

No mouse? The same settings are in Jellyfin's plugin configuration API, and
switching libraries, checking settings and replacing the token have their own
endpoints; see the [user guide](docs/USER_GUIDE.md#without-the-settings-page).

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
  private. If one got out, replace the token on the settings page.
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

## If the power goes

Archives are only ever read, so a crash or a power cut cannot harm them, and
Jellyfin puts the rest right by itself at its next start: views come back with
the same items, a switch between modes that was cut off is finished, and a
drive or network share that wakes up later than Jellyfin is picked up within a
minute or so. This is tested by cutting the power, over and over, in the
middle of everything the plugin does. The
[user guide](docs/USER_GUIDE.md#crashes-and-power-cuts) has the details and the
two rare cases that need a hand.

## Changing your mind

Uninstall it from Dashboard > Plugins and restart. That removes everything
the plugin added: the archive items with their pictures, the scheduled task,
the settings file, the views and their folder. Any Full-mode library points at
its real folder again. No hard feelings.

It also removes the covers Jellyfin drew for libraries that held archives
(they may show archived films); Jellyfin draws new ones at the next scan.
Covers you chose yourself stay.

Two things can keep it from being that tidy, and Jellyfin's log then has a line
from "Archive Folders" about it:

- **A real folder could not be reached.** Its library keeps using the view's
  path, where a link to the real folder stays behind. Ordinary files are back
  as soon as the folder is. To finish, add the real folder to the library in
  Dashboard > Libraries, scan, and remove the old path there.
- **A folder or file could not be removed** (permissions, something still
  using it). Look for `archive-folders` in Jellyfin's data folder and
  `Jellyfin.Plugin.ArchiveFolders.xml` in its plugin configuration folder, and
  delete them.

Jellyfin may also keep its own small record of when the scheduled task last ran.

Disabling the plugin instead does the same for libraries and items but keeps
your settings, for when you change your mind back.

If you delete the plugin's files by hand instead, reinstall it and then
uninstall it from the Dashboard to tidy up. Until then, Basic-mode archive
items stay listed but will not play, and Full-mode libraries keep working
for ordinary files through a link left at each view's path.

## Who made this

The code was written by an AI coding agent (Claude Code) working from a
written specification inside a sandbox. It is checked by an automated test
suite that compares archive libraries with the same content in plain folders,
in both modes. Part of the code was reviewed by a second AI session. No
person has audited it line by line, so please read "Before you get excited"
one more time.

One thing we are quite strict about: every test run starts and ends by
checking that no archive was modified. Content, size, permissions and
timestamps all have to match.

Later versions were written the same way and checked with the same acceptance
suite plus new tests. The reports for [0.1.2](docs/REPORT_0.1.2.md) and
[0.1.1](docs/REPORT_0.1.1.md) list what passed and, first, what did not.

If you want the long version, there is a [user guide](docs/USER_GUIDE.md), a
[test report](docs/REPORT.md), the [design decisions](docs/adr/) and a list
of [dependencies and licences](docs/DEPENDENCIES.md).

## Found a bug?

Quite possibly. Open an issue and tell us what you tried, what you expected
and what happened instead. The archive type and your Jellyfin version help a
lot.

## Licence

GNU General Public License v3.0 only. See [LICENSE](LICENSE), and
[NOTICE](NOTICE) for the copyright.

Parts of Basic mode are adapted from the Jellyfin server, copyright Jellyfin
Contributors, also under the GPL; NOTICE lists them file by file. Compressed
RAR, 7z, xz and zstd data is unpacked by the SharpCompress library that
Jellyfin ships. The plugin does not include it, but you should know that its
RAR part comes from unRAR, whose terms forbid one use: building a RAR
compressor from it.

Jellyfin is a name of the Jellyfin project, and RAR of its owner. They appear
here only to say what the plugin works with.
