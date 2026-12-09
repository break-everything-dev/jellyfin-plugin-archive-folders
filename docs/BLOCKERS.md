# Blockers (spec section 4)

> **Historical (2026-12-06).** The owner answered this report by changing the spec: Basic mode
> (with three accepted differences) and Full mode with FUSE as the one optional dependency (spec
> section 1a). The plugin was then built; see [REPORT.md](REPORT.md) for its results.

Date: 2026-12-06. Target: Jellyfin 12.4 (tag `v12.4`, commit 83d0d0e7), built from source.
Source line numbers refer to that tag (checked out at `/tmp/src/jellyfin` during the run).

**Summary.** R4 (an archive is indistinguishable from a folder) cannot be met with the public
plugin surface only (R1). Jellyfin 12.4 equates "a local media item" with "bytes at a real file
path": every item whose path is not a real file loses downloads and trickplay, and is never removed
by the server when it disappears. The only ways to put real files behind those paths are
extraction to disk (forbidden by R5.4), a FUSE mount or similar (forbidden by R1.3/R1.4), or
patching/decorating the server (forbidden by R1.2). The Phase 1 gate therefore failed, and plugin
feature work stopped as the kickoff prescribes. The host-independent archive library (which is not
blocked) was finished.

## What was tried

The spike in `spike/ArchiveSpike` is the closest compliant architecture I could find:

- An `IItemResolver` (public) claims `*.zip` and resolves the archive as the folder it stands for by
  calling the public `ILibraryManager.ResolvePath(..., IDirectoryService)` with a plugin
  `IDirectoryService` that lists the archive's entries. The built-in resolvers then produce the same
  built-in item types (Movie, Series/Season/Episode, MusicAlbum/Audio) they would for a folder.
- Entries get `http://127.0.0.1:8096/ArchiveFolders/v/...` paths, served by a plugin controller
  with HTTP range support straight from the archive (nothing written to disk).
- An `ILibraryPostScanTask` creates the children of archive folders (the server never enumerates
  non-file folders, `Folder.cs:430`) and refreshes them with `EnableRemoteContentProbe`.

Runs on a fresh 12.4 server, plain library and archive library of the same content side by side
(`spike/run_spike.py /tmp/jf-fixtures zip-store`, output in `docs/spike/zip-store-differential.txt`):

| Capability (R4.2) | Plain folder | Archive (spike) | Blocked by |
|---|---|---|---|
| Items, types, hierarchy | yes | yes (movies, series, album) | - |
| Media streams, runtime (probe) | yes | yes | - |
| Range reads (`/Videos/{id}/stream?static=true`) | 206, bytes equal | 206, bytes equal | - |
| HLS transcode playlist | 200 | 200 | - |
| **Download** (`/Items/{id}/Download`) | 200 | **400** | B1 |
| **Trickplay** | generated | **none** | B2 |
| **Removal when the source disappears / plugin deleted by hand** | removed | **stays forever, unplayable (404)** | B3 |
| **Direct play from clients not on the server machine** | yes | **no: path is a 127.0.0.1 URL** | B4 |
| External subtitle (`.en.srt` next to the video) | found | **missing** | B5 |
| Primary image (embedded / screen grab) | yes | **missing** | B5 |
| Episode/season numbers, album artist, MusicArtist folder | yes | **missing / Folder** | B6 (probably fixable) |
| Delete from the UI | yes | no | accepted by A8 |

## B1. Downloads (R4.2 "downloads"; R4.4)
- `Video.CanDownload()` returns `IsFileProtocol` (`MediaBrowser.Controller/Entities/Video.cs:444-451`);
  same for `Audio` (`Audio/Audio.cs:85-88`) and `Book`.
- `LibraryController.GetDownload` throws "Item does not support downloading" when `CanDownload` is
  false and otherwise returns `PhysicalFile(item.Path, ...)` (`Jellyfin.Api/Controllers/LibraryController.cs:688-718`).
  The bytes must exist as a real file at `item.Path`.
- Evidence: `GET /Items/{id}/Download` -> HTTP 400 for every archive-backed item, 200 for the plain
  twin; `CanDownload` false in the API, so the web client hides the Download action (visible
  difference, R4.4).
- Any compliant path: none. A real file at `item.Path` needs extraction (R5.4) or a mount (R1.3).

## B2. Trickplay (R4.2 "trickplay")
- `TrickplayManager` takes the media source path and returns early unless `File.Exists(mediaPath)`
  (`Jellyfin.Server.Implementations/Trickplay/TrickplayManager.cs:408-413`).
- Evidence: with trickplay extraction enabled for both libraries, plain items have trickplay and
  archive items do not.
- Closest alternative: the plugin could generate the tiles itself through ffmpeg from the loopback
  URL and register them via `ITrickplayManager` (public). Not tried; it duplicates server logic and
  would still differ whenever the server's own generator changes.

## B3. Removal and manual uninstall (R5.3, R5.2, R4.5)
- During folder validation the server skips children that cannot be deleted
  (`MediaBrowser.Controller/Entities/Folder.cs:557`) and only removes file-protocol children
  (`Folder.cs:597`). `BaseItem.CanDelete()` returns `IsFileProtocol` (`BaseItem.cs:868-875`).
- So items with a non-file path are never removed by the server: not when the archive disappears
  and not when the plugin that created them is gone.
- Evidence (`docs/spike/manual-removal-orphans.txt`): plugin folder deleted by hand, server
  restarted, two library scans -> every archive item still listed; every stream request 404.
  R5.3 requires them to disappear on the next start or scan.
- Closest alternative: none without the plugin running. With the plugin installed it can delete its
  own items (`ILibraryManager.DeleteItem`) on archive removal and in `OnUninstalling`, which covers
  R5.2 and R4.5 but not R5.3.

## B4. Direct play on every client (R4.2 "on every client, with no client changes")
- An `Http` media source is played by the client from `mediaSource.Path` itself. The web client
  refuses a `localhost`/`127.0.0.1` path unless it runs on the server machine and then falls back
  to direct stream or transcode (`jellyfin-web src/components/playback/playbackmanager.js:587-627`).
- The path is stored at scan time, so it cannot carry the address each client uses. Plugin media
  sources (`IMediaSourceProvider` with a live stream) would make the server relay the bytes, but
  then `PlaybackInfo` differs (`RequiresOpening`, `LiveStreamId`) and direct play is no longer
  direct play.
- Evidence: `POST /Items/{id}/PlaybackInfo` returns `Protocol=Http, Path=http://127.0.0.1:8096/...,
  SupportsDirectPlay=true` for archive items, `Protocol=File` for plain ones.

## B5. Local metadata: external subtitles/audio, images, NFO (R4.2, A6)
- `MediaInfoResolver` does not look for external subtitle/audio files for non-file items
  (`MediaBrowser.Providers/MediaInfo/MediaInfoResolver.cs:92,169,209,285`).
- Embedded image extraction and screen grabs skip non-file items (`VideoImageProvider.cs:126`,
  `EmbeddedImageProvider.cs:237`, `AudioImageProvider.cs:148`); local providers (NFO, local artwork) are
  skipped because `SupportsLocalMetadata` is `IsFileProtocol` (`BaseItem.cs:390`,
  `ProviderManager.cs:578`).
- Probing of non-file items only happens with `EnableRemoteContentProbe` (`ProbeProvider.cs:190,248`).
- Evidence: the `.en.srt` subtitle and the Primary image are missing for archive items.
- Closest alternative: plugin providers that do the same work over the loopback URL. Possible in
  principle; the result would only be "the same" as long as the plugin mirrors server behaviour.

## B6. Identification (likely fixable, listed for completeness)
Episode/season numbers, album artist and the MusicArtist type differed in the spike. These come
from code paths that inspect real folders/paths; I did not establish whether a plugin can
reproduce them exactly. They are not the reason the gate failed.

## What a user would notice with the closest compliant design
Archive-backed movies, episodes and songs appear and play (via direct stream/transcode from other
devices), but: no Download button; no trickplay thumbnails while seeking; no external subtitles or
NFO/artwork from inside the archive; no generated thumbnail images; and if the plugin is ever
removed without its uninstaller, dead entries stay in the library until removed by hand.

## B7. Full mode, plugin folder deleted by hand: empty folders the server leaves (T6 second half, T20) — 2026-12-07
- **Requirement:** T6 repeats the clean-uninstall check with the plugin folder deleted by hand
  instead of uninstalled: after a restart and one scan, no added paths.
- **What happens in Full mode:** without the plugin the views are gone, the server sees the real
  folders, and its next scan removes every archive item (archive rows 0, orphan rows 0, no log
  errors, plain content plays). What remains are empty two-character "bucket" folders
  (`data/trickplay/<xx>`, `data/metadata/library/<xx>`) above the items' deleted metadata and
  trickplay folders. In the trial run (4 variants): 33 such paths.
- **Why the plugin cannot prevent it:** when the folder is deleted by hand, no plugin code runs.
  The server's `LibraryManager.DeleteItem` deletes `<xx>/<id>` (`GetMetadataPaths`,
  `DeleteExternalItemFiles`) but never the empty `<xx>` above it.
- **Measured control, no plugin at all** (`scratchpad/bucketctl.py`, 2026-12-07 ~18:55): a plain
  Movies library with trickplay on; two film folders removed by hand; one scan. Left behind:
  `data/data/trickplay/20`, `data/data/trickplay/4d`, `data/metadata/library/07`, `…/20`, `…/4d`,
  all empty. Jellyfin 12.4 does this for any folder that disappears.
- **What the plugin does where it can:** uninstall through the Dashboard removes the archive items
  itself, together with the bucket folders it empties, before the views go (T6 first half passes
  in Full mode). Basic mode does the same on uninstall and on disable.
- **Closest compliant alternative:** none within the rules. It would need code that runs after the
  plugin is gone, or a change to the server's `DeleteItem` that removes emptied bucket folders
  (a server patch, R1).
- **What the user would notice:** nothing in Jellyfin itself. A few empty folders stay in its data
  directory: the same ones it leaves whenever a folder is removed from a library.
- **Status 2026-12-09 (kickoff 4):**
  - The owner accepted the bucket folders as the server's own behaviour. T6/T20 now ignore
    exactly those kinds, measured by the T6-control row.
  - With separate views, what remains is different: libraries stay pointed at the view paths
    (links to the real folders). Plain films get new ids, and the server drops the trickplay
    folders of their old ids: 15 REMOVED paths in run 17, nothing added.
  - Still a reported failure of T6 (second half) and T20 in Full mode; see SPEC_QUESTIONS 8 and
    REPORT item 2.
  - Same reason as above: no plugin code runs once the folder is deleted.
