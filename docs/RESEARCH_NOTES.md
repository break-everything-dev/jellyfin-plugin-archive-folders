# Research notes (starting points, checked 2026-12-06)

Facts below were read from the upstream repositories on that date. Re-check
them; versions move.

## Versions
- Latest Jellyfin server tag: `v12.4`. The server and `MediaBrowser.Controller`
  target `net10.0`. Jellyfin 12.0 replaced the 10.x numbering and required
  plugins to be rebuilt.
- `jellyfin/jellyfin-plugin-template` (last commit 2026-09-17) still targets
  `net9.0`, `Jellyfin.Controller`/`Jellyfin.Model` `10.11.5` and
  `targetAbi: 10.11.0.0`. It must be moved to the current release: check which
  package versions NuGet actually offers for 12.x.

## Uninstall (matters for R5.2)
- `InstallationManager.UninstallPlugin` calls `plugin.Instance.OnUninstalling()`,
  then `PluginManager.RemovePlugin`, then flags a pending restart.
- `RemovePlugin` deletes only the plugin's own directory. If that fails it
  marks the plugin deleted and removes it at the next start.
- The configuration file (`<plugins>/configurations/<Assembly>.xml`), the
  plugin's `DataFolderPath` and anything in the cache are NOT removed by the
  server. `BasePlugin.OnUninstalling()` is the hook for that.
- Library items the plugin caused to exist are not removed by the server at
  uninstall time either.

## Extension points
- `IItemResolver` and `IResolverIgnoreRule` implementations are discovered
  automatically (`ApplicationHost`, `GetExports<...>`), as are
  `IMediaSourceProvider` implementations. `IMultiItemResolver` exists next to
  `IItemResolver` in `MediaBrowser.Controller/Resolvers`.
- Also present in `MediaBrowser.Controller/Library`: `IDirectStreamProvider`,
  `ILiveStream`, `ILibraryPostScanTask`, `ILibraryMonitor`.
- Template guidance: register services with `IPluginServiceRegistrator`; use
  `IHostedService` for background work (the main plugin class cannot be one);
  settings page via `IPluginConfigurationPage`.

## Things already in the server
- `SharpCompress` is pinned in the server's `Directory.Packages.props`
  (0.50.4). Decide deliberately whether to use the host's copy or bundle one;
  two versions in one process is a known source of plugin load failures.
- `BookResolver` claims `.azw .azw3 .cb7 .cbr .cbt .cbz .epub .mobi .pdf`.

## Open questions the spike must answer with evidence
1. How does the scanner list a folder's children (`IDirectoryService`,
   `IFileSystem`), and can an item whose children do not exist on the real
   file system be produced with public APIs and built-in item types only?
2. What does media probing hand to ffprobe: the item path, or a media source
   the plugin can supply (for example a loopback HTTP URL with range support
   served by a plugin controller)?
3. Which playback paths (direct play, remux, transcode, subtitles extraction,
   trickplay, image extraction, downloads) read the item's `Path` directly?
4. Seeking in compressed entries without a disk cache (R3.2, R5.4): what
   each format allows (deflate has no index, so seek points with their 32 KB
   window must be built while decoding; bzip2 and xz have blocks; zstd may be
   seekable; solid RAR and 7z decode only from the start of a block). Measure
   memory per seek point and seek time before choosing spacing.
6. Archives inside archives (R3.6): a stored archive inside a stored archive
   is offset arithmetic; anything compressed in the chain stacks one decoder
   per level. Measure the cost per level.
5. Managed decoders and their licences for RAR and 7z; behaviour when absent
   (R3.4).

Read the server source at the tag you target; do not rely on memory of older
versions.
