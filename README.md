# Archive Folders for Jellyfin

A Jellyfin 12.4 plugin that makes archives in a library (zip, rar, 7z, tar, tar.gz/bz2/xz/zst,
single .gz/.bz2/.xz/.zst, split sets, archives inside archives) appear as the folders and files
they contain, without extracting anything to disk.

Results, measured times and every known limitation are in [docs/REPORT.md](docs/REPORT.md).
How to install and use it is in [docs/USER_GUIDE.md](docs/USER_GUIDE.md).

## Two modes

- **Basic mode** (every platform, no dependency): archive items are served by the plugin through
  the server. Three accepted differences from real folders: no Download for archive items, other
  devices get the stream through the server instead of direct play, and archive items stay listed
  if the plugin is deleted by hand instead of being uninstalled. This is the tested mode.
- **Full mode** (Linux x86-64 with FUSE): a read-only view is mounted over each library folder,
  so the server sees real files. It is written ([docs/adr/0003-full-mode.md](docs/adr/0003-full-mode.md))
  and its filesystem layer is unit-tested without a mount, but it has **never been mounted**: the
  build sandbox has no FUSE. Its acceptance tests are "not run".

The plugin picks Full mode when FUSE is usable and otherwise Basic mode, and says why on its
settings page; Basic mode can be forced there.

In Basic mode the plugin runs a small listener of its own that hands archive contents to Jellyfin's
ffmpeg. It listens on 127.0.0.1 only and refuses every request without its secret token. It serves
only GET/HEAD for files inside archives in your library folders, and nothing leaves the machine.
Details, including what happens if its port is taken, are in [docs/USER_GUIDE.md](docs/USER_GUIDE.md).

## What is here

- `src/ArchiveFolders.Core`: host-independent .NET 10 library that reads archives as folders
  (random access, in-memory seek points under a memory cap, hostile-input checks).
- `src/ArchiveFolders.Core.Tests`: unit tests against the generated fixtures.
- `src/Jellyfin.Plugin.ArchiveFolders`: the plugin (Basic mode, Full mode, settings page).
- `src/ArchiveFolders.Probe`: developer tool (listing, reference-tool comparison for T15, benchmarks).
- `scripts/acceptance/run.sh`: the acceptance suite against real Jellyfin 12.4 servers.
- `docs/adr/`: architecture decisions; `docs/DECISIONS.md`: dated decision log.

RAR, LZMA, xz and zstd decoding uses the SharpCompress the Jellyfin server already ships; nothing
third-party is bundled ([docs/DEPENDENCIES.md](docs/DEPENDENCIES.md)).

## Building and testing

```sh
PATH=/opt/rarwrap:$PATH scripts/make-fixtures.sh /tmp/jf-fixtures   # generated media and archives
cd src && dotnet build Jellyfin.Plugin.ArchiveFolders.slnx -c Release -m:1
dotnet test ArchiveFolders.Core.Tests/ArchiveFolders.Core.Tests.csproj -c Release --no-build
cd .. && scripts/package.sh 0.1.0.0          # dist/archive-folders_0.1.0.0.zip + dist/manifest.json
scripts/acceptance/run.sh                     # needs Jellyfin 12.4 in /opt/jellyfin-12.4
```

Licence: GPL-3.0.
