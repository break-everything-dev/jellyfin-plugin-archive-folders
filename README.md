# Archive Folders for Jellyfin

Goal: let a Jellyfin library contain archives (zip, rar, tar, gz, 7z...) that behave exactly like
the folders they contain, without extracting anything to disk.

## Status: no installable plugin

**There is no plugin to install.** The feasibility gate failed. Jellyfin 12.4 ties several
features to media being a real file on disk: downloads, trickplay, external subtitles, local
artwork and NFO files, direct play on other devices, and removing items whose source is gone.
A plugin may only use the public plugin API: no server patches, no FUSE or mounts, no
extraction. Under those rules it cannot make archive contents behave like a folder.

The evidence, with the exact server code responsible, is in [docs/BLOCKERS.md](docs/BLOCKERS.md)
and [docs/adr/0001-architecture.md](docs/adr/0001-architecture.md). The full report is
[docs/REPORT.md](docs/REPORT.md).

## What is here

- `src/ArchiveFolders.Core`: a host-independent .NET 10 library that reads archives as folders.
  It is finished and tested, and does not depend on Jellyfin.
  - Formats: zip (stored/deflate/ZIP64, split), RAR 4/5 (stored, compressed, multi-volume), tar,
    tar.gz/bz2/xz/zst, 7z (stored/LZMA/LZMA2), and single .gz/.bz2/.xz/.zst files.
  - Split sets in every common naming, read across pieces in place.
  - Archives inside archives, with a depth limit.
  - Random access with in-memory seek points under a memory cap. Nothing is ever written to disk.
  - Hostile input (traversal names, symlinks, bombs, corrupt or encrypted archives) is skipped
    with a warning.
  - RAR, LZMA, xz and zstd decoding uses the SharpCompress already shipped by the Jellyfin
    server; nothing third-party is bundled ([docs/DEPENDENCIES.md](docs/DEPENDENCIES.md)).
- `src/ArchiveFolders.Core.Tests`: unit tests against the generated fixtures (`scripts/make-fixtures.sh`).
- `src/ArchiveFolders.Probe`: a developer tool that lists archives, checks them against
  reference tools (T15) and measures read and seek times.
- `spike/`: the Phase 1 experiment against a real Jellyfin 12.4 server, with its outputs in `docs/spike/`.
- `scripts/acceptance/run.sh`: the acceptance suite entry point. With no plugin, the
  plugin-level tests are reported as failing.

## Running the tests

```sh
PATH=/opt/rarwrap:$PATH scripts/make-fixtures.sh /tmp/jf-fixtures   # generated media and archives
cd src && dotnet build Jellyfin.Plugin.ArchiveFolders.slnx -c Release -m:1
dotnet test ArchiveFolders.Core.Tests/ArchiveFolders.Core.Tests.csproj -c Release --no-build
cd .. && scripts/acceptance/run.sh
```

Licence: GPL-3.0.
