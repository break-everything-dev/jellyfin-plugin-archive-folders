# ADR 0001: Architecture for archives-as-folders in a Jellyfin plugin

Status: decided 2026-12-06 - **gate failed** (see `docs/BLOCKERS.md`).

## Context
R4 requires an archive to behave exactly like a folder for every library type, client and server
feature (downloads, trickplay, subtitles, images...). R1 allows only the public plugin surface: no
patches, no decorating core services, no reflection, no mounts/FUSE, nothing needing root. R5.4
forbids extracting media to disk. Target: Jellyfin 12.4.

## Options considered
1. **Real files on disk** (extract entries next to or away from the archive, or a default-on cache).
   Gives the server real paths, so every feature works. Rejected: R5.4 (and R2 if next to the archive).
2. **Mount** (FUSE, WinFsp, macFUSE, overlay, symlinks). Real paths without extraction. Rejected:
   R1.3 (root/kernel modules/manual setup) and R1.4 (platform-specific).
3. **Replace or decorate `IFileSystem` / `IDirectoryService` / `IMediaSourceManager`.** The server
   would see virtual files as real ones in enumeration. Rejected: R1.2 forbids replacing or decorating
   core services; and it would still fail wherever the server opens files itself (`File.Exists`,
   `PhysicalFile`, ffmpeg arguments).
4. **`.strm`/shortcut items.** Needs a real `.strm` file per entry on disk; `ProbeProvider` reads it
   with `File.ReadAllLines(item.Path)`. Rejected: R2/R5.4 (files written), and shortcut items behave
   as remote items anyway.
5. **Virtual items with HTTP paths served by a plugin controller** (the spike). Public APIs only:
   `IItemResolver`, `ILibraryManager.ResolvePath/ResolvePaths` with a plugin `IDirectoryService`,
   `ILibraryPostScanTask`, an ASP.NET controller with range support, the host's SharpCompress. Built
   and measured; nothing written to disk.
6. **Custom item types or database changes.** Rejected by R5.3 (built-in types only, no schema change).

## Evidence
The spike (option 5) produces the right items and probes them, and range reads and transcoding work.
It misses downloads, trickplay, external subtitles, images and local metadata. Its items are never
removed by the server, and off-server clients cannot direct play them. Measured differences and
server code references: `docs/BLOCKERS.md`, `docs/spike/`.

## Decision
No option satisfies R1 together with R4. As the kickoff prescribes, plugin feature work stops here.
The host-independent archive library (`src/ArchiveFolders.Core`) is unaffected by the blocker and
has been completed and tested, so it can serve any future design. Such a design would need either a
server-side change upstream (for example, an archive-aware `IFileSystem`/media path abstraction) or
an owner decision relaxing R4/R5.3 to what option 5 can do.

## Risks of option 5 if the owner relaxes the bar
Orphan items after manual removal (R5.3), the loopback URL baked into item paths (a port or base-URL
change breaks every archive item until a rescan), and every server feature built on real paths
silently missing for archive items.
