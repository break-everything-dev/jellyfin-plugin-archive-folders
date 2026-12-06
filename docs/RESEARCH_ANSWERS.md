# Research answers (Phase 1)

Server: Jellyfin 12.4 built from source (`/opt/jellyfin-12.4`). Evidence: the spike
(`spike/ArchiveSpike`, `spike/run_spike.py`), outputs in `docs/spike/`.

1. **Listing children; items without real children.** Children are enumerated only for file-protocol
   folders (`Folder.cs:430`, `GetNonCachedChildren` via a `DirectoryService` the server creates itself,
   e.g. `LibraryManager.cs:1499`). A plugin *can* produce built-in items for entries that do not exist
   on disk: `ILibraryManager.ResolvePath`/`ResolvePaths` accept an `IDirectoryService`, so the built-in
   resolvers classify plugin-listed entries. The children must then be created by the plugin (post-scan
   task). Verified: Movie, Series/Season/Episode, MusicAlbum/Audio created from zip-store archives.
2. **What probing hands to ffprobe.** The item's path/protocol (`MediaSourceManager.GetPathProtocol`:
   `://` = non-file). Non-file items are probed only with `EnableRemoteContentProbe`
   (`ProbeProvider.cs:190,248`); then ffprobe gets the URL. Verified: the loopback range URL probes
   correctly (streams and runtime equal the plain twin).
3. **Paths read directly.** Download (`PhysicalFile(item.Path)`), trickplay (`File.Exists`), image
   extraction, external subtitle/audio discovery, NFO/local images, item removal all require a real
   file. Static streaming proxies remote sources and forwards Range (verified: 206, bytes equal);
   transcoding passes the URL to ffmpeg (verified: HLS playlist 200). Clients direct play `Http`
   sources from the path itself (web: `playbackmanager.js:587-627`). Details: `docs/BLOCKERS.md`.
4. **Seeking compressed entries without a disk cache.** Implemented and unit-tested in the library:
   deflate seek points every 2 MB of output at block boundaries, ~32 KB window each; bzip2 seek points at
   block starts (a few bytes each); xz/zstd/LZMA/compressed RAR restart from the start (or the nearest
   independent block). Seek points live in a shared LRU memory budget (default 256 MB).
5. **RAR/7z decoders and licences.** 7z LZMA/LZMA2 and compressed RAR use the SharpCompress 0.50.4 the
   server already ships (not bundled). Its RAR code carries the unRAR licence restriction (R6.5), so it
   must not be bundled; the plugin's own code parses RAR headers and reads stored entries by offset.
   When the host copy is missing, `HostDecoders.Check` reports the format unavailable (R3.4).
6. **Nesting cost.** Stored-in-stored is offset arithmetic (a slice of a slice, no copy); each
   compressed level adds one decoder with its own seek points from the shared budget. All nested
   fixture variants read byte-identical in the unit tests.
