# ADR 0002: Basic mode

Status: accepted 2026-12-06. Builds on the Phase 1 spike (ADR 0001, BLOCKERS.md). Spec: R7.4–R7.7.

## Context
Basic mode is the plugin without FUSE. Archive entries become built-in Jellyfin items with
non-file (`Http`) paths, and the plugin serves their bytes. R7.4 accepts exactly three differences
from plain folders: no Download, off-server devices stream through the server, and entries remain
if the plugin is removed without its uninstaller. Everything else the gate report listed (B2, B5,
B6) must be provided by the plugin. Each such mirrored feature must be able to fail alone (R7.5).
Item addresses must survive a server port or base-URL change (R7.6).

Facts from the 12.4 source that drive the design:
- Item IDs are `MD5(type + lower-cased path)`, assigned unconditionally after every resolve
  (`ResolverHelper.cs:36,76`). Movie watch state without provider IDs is keyed by the item ID.
- Every static media source, ffprobe and ffmpeg use `item.Path` (`MediaSourceManager.cs:383`,
  `FFProbeVideoInfo.cs:162`).
- Folders with non-file paths are never enumerated by the server (`Folder.cs:430`). Non-file
  children are never removed by the server (`Folder.cs:557,597`).

## Decisions

### 1. Item addresses: a plugin-owned loopback endpoint (R7.6)
Item paths are `http://127.0.0.1:<P>/<token>/<archive-key>/<entry path>`:
- `P` is a port the plugin picks once (first free port in a fixed range) and stores in its
  configuration.
- `token` is a random secret stored in the configuration. Without it the endpoint returns 404, so
  other local users cannot read archive contents.
- `archive-key` is the base64url of the archive's real path (the first piece for split sets).
- In names, `%`, `#`, `?`, double quotes, backslashes and control characters are percent-encoded: the
  server puts these paths into ffmpeg command lines between double quotes (0.1.2.0, DECISIONS 2026-12-24).
- `P` and `token` can be changed on the settings page while the server runs. The next scan makes the items
  again at the new address, and they take over the old items' watch state and list entries (0.1.2.0).

The bytes are served by the plugin's own Kestrel listener bound to **127.0.0.1 only**, not by the
server. So **the server's port and base URL appear nowhere in item paths**: changing them changes
no path, no ID and no watch state, and needs no rescan (T18).

If `P` is taken at start-up by another program, the plugin moves to a new port. It rewrites the
paths of its items in place (`ILibraryManager.UpdateItemAsync`, IDs kept), and migrates user data
to the new IDs when the next scan re-creates the items. That is logged as a warning and covered by
a test. The listener accepts connections only from the loopback interface; the plugin still makes
no outbound connections (R5.7, see SPEC_QUESTIONS 3).

Direct play: on the server machine, clients play `127.0.0.1:<P>` directly. Elsewhere the web
client sees a loopback address and streams through the server (`playbackmanager.js:587`), which is
R7.4 exception 2. The server relays with Range support (`FileStreamResponseHelpers`, verified in
the spike).

### 2. Items and hierarchy
- An `IItemResolver` claims archive sets. It groups split pieces with `SplitSetDetector` from the
  sibling listing, and ignores other pieces and recovery files. It resolves each set as the folder
  or file it stands for, by calling `ILibraryManager.ResolvePath` with an `ArchiveDirectoryService`.
  That directory service presents archive trees as directories, so the **built-in resolvers**
  decide the item types exactly as for folders.
- The same resolver claims real folders that *contain* archives (for example an artist folder
  holding album archives). It re-resolves them through the archive-aware directory service, so
  type detection that looks one level down (MusicArtist, Series) sees the archives as folders. The
  item path stays the real path, so the server keeps enumerating it.
- Children of archive folders are created by the plugin (`ResolvePaths` with the same directory
  service, then `CreateItems`). This happens:
  - after each library scan (`ILibraryPostScanTask`);
  - when an archive item is added outside a full scan (`ILibraryManager.ItemAdded`, which is how
    real-time monitoring adds a new archive).
- New and changed items are refreshed through `IProviderManager` with `EnableRemoteContentProbe`.
  The server's own ffprobe then fills streams, runtime and chapters.
- Archives are opened only when needed, through the shared `ArchiveFileSystem` (one per server).
  A bounded LRU of open archives and the shared memory budget keep resources bounded.

### 3. Closing the gaps, each as an isolated mirrored feature (R7.4, R7.5)

| Gap | Server code that skips non-file items | Plugin feature (public API) |
|---|---|---|
| Episode/season numbers (B6) | `LibraryManager.FillMissingEpisodeNumbersFromPath` only for file protocol (LibraryManager.cs:3320) | `ICustomMetadataProvider<Episode>`: the same `Emby.Naming` `EpisodeResolver` (Jellyfin.Naming package) on the entry's virtual path |
| Audio tags: artist, album artist, track/disc, genres... (B6) | `AudioFileProber.FetchDataFromTags` opens `new ATL.Track(audio.Path)` | `ICustomMetadataProvider<Audio>`: ATL (host copy) on the entry stream, the same field mapping |
| MusicArtist / Series type of real folders holding archives (B6) | Built-in resolvers list real directories only | Section 2: archive-aware re-resolve of such folders |
| External subtitles and audio (B5) | `MediaInfoResolver.cs:92,169,209,285` | `ICustomMetadataProvider<Video>` ordered after the probe: finds siblings with the `Emby.Naming` external-path rules, appends them as external streams with loopback URLs (`IMediaStreamRepository.SaveMediaStreams`). Delivery works because `SubtitleEncoder` reads Http paths (SubtitleEncoder.cs:174) |
| Embedded images and screen grabs (B5) | `EmbeddedImageProvider.cs:237`, `VideoImageProvider.cs:126`, `AudioImageProvider.cs:148` | `IDynamicImageProvider`s **named exactly like the built-in ones** ("Embedded Image Extractor", "Screen Grabber", "Image Extractor"), so the library's fetcher settings enable or disable them exactly as for files. They use `IMediaEncoder.ExtractVideoImage`/`ExtractAudioImage` with the loopback URL |
| Local artwork (folder.jpg, poster.jpg, fanart...) (B5) | Local providers need `SupportsLocalMetadata` (`BaseItem.cs:390`) | `IDynamicImageProvider` returning the image stream from the archive (the server stores it in its own image cache, like any fetched image) |
| NFO (B5) | Local metadata providers skipped (`ProviderManager.cs:578`); the NFO parsers are not in the public plugin surface | `ICustomMetadataProvider<T>` with the plugin's own NFO reader for the common Kodi fields |
| Trickplay (B2) | `TrickplayManager.cs:409` (`File.Exists`) | Plugin task honouring the same library and server trickplay options: `IMediaEncoder.ExtractVideoImagesOnIntervalAccelerated` on the loopback URL, then `ITrickplayManager.CreateTiles` and `SaveTrickplayInfo` |

**Isolation (R7.5).** Every row is a feature behind a `FeatureGuard`:
- The feature runs only inside a guard that catches everything except cancellation.
- At start-up the guard checks the server interfaces the feature uses (the types and members
  exist), so a changed server API disables the feature instead of failing at a random moment.
- On the first failure the feature switches itself off, logs one warning ("<feature> failed and
  is off; it needs updating for Jellyfin <version>: <reason>"), and shows the same on the settings
  page.
- Playback and scanning never depend on a mirrored feature: they are not behind a guard, and no
  guard can stop them.
- A test switch (`FailFeature` in the configuration, used only by T17) makes a chosen feature
  throw, to prove it fails alone.

### 4. Removal
- **Archive removed, renamed or replaced.** After every scan, and on library-monitor change
  events, a reconcile pass compares the plugin's items with the archives on disk and deletes items
  whose archive or entry is gone (`ILibraryManager.DeleteItem`, `DeleteFileLocation = false`).
  A rename is a removal plus an addition, the same as renaming a folder. A replaced archive (new
  size or modification time) has its entries re-synchronised.
- **Disable** (the plugin's configuration switch) and **uninstall** (`OnUninstalling`) delete
  every plugin item and the plugin's bookkeeping and configuration. Only the plugin folder is left
  for Jellyfin to remove (R5.2). After a restart the server has no trace.
- **Removal without the uninstaller** leaves entries (R7.4 exception 3, B3). The documented remedy
  is to reinstall and uninstall from the Dashboard (T20).

### 5. Deletion protection (R2.4, A8)
Items with non-file paths report `CanDelete = false` (`BaseItem.cs:868`), so neither the UI nor the
API can delete them. The plugin never deletes anything on disk.

## Consequences and risks
- Mirrored features copy server behaviour and can drift from it when Jellyfin changes. The
  guards and per-feature status make that visible instead of breaking playback.
- The loopback port is one more thing that can collide. The stored-port design keeps that out of
  the common path (server port changes).
- Entry names containing `#`, `?` or `%` must be escaped in the URL. Names are taken from the
  directory service, but resolvers that parse names from paths could see the escapes. A test
  covers this.
