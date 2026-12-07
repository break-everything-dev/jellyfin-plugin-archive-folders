# Dependencies and licences (R6.5)

Project licence: GPL-3.0 (template `LICENSE`). Licences checked from the package nuspec files in the
local NuGet cache, or the upstream `LICENSE` file where the nuspec only gives a URL (2026-12-06).

## Runtime: what a plugin build would ship
**Nothing third-party is bundled.** The archive library (`src/ArchiveFolders.Core`) has one runtime
dependency:

| Package | Version | Licence | Bundled? | Use |
|---|---|---|---|---|
| SharpCompress | 0.50.4 | MIT (nuspec). Its RAR decompression code is derived from unRAR and carries the unRAR licence restriction ("not allowed to use this source to re-create the RAR compression algorithm"), which is not GPLv3-compatible. | **No.** Jellyfin 12.4 ships this exact version (`/opt/jellyfin-12.4/SharpCompress.dll`, `jellyfin.deps.json`); the plugin would use the host's copy. | Compressed RAR entries, 7z LZMA/LZMA2, xz, zstd. Our own code handles zip, deflate, gzip, bzip2, tar, 7z and RAR headers, and stored entries. |

If the host's SharpCompress is missing or incompatible, `HostDecoders.Check` reports the affected
formats as unavailable with the reason, and everything else keeps working (R3.4).

## The Jellyfin plugin (src/Jellyfin.Plugin.ArchiveFolders), checked 2026-12-07
The package (`dist/archive-folders_*.zip`) holds only `Jellyfin.Plugin.ArchiveFolders.dll`,
`ArchiveFolders.Core.dll` and `meta.json`. Every reference is provided by the server at run time
(`ExcludeAssets=runtime`, `CopyLocalLockFileAssemblies=false`):

| Package / framework | Version | Licence (nuspec) | Bundled? | Use |
|---|---|---|---|---|
| Jellyfin.Controller, Jellyfin.Model, Jellyfin.Naming | 12.4.0 | GPL-3.0-only | No (server) | Plugin API |
| z440.atl.core | 7.18.0 | MIT | No (`/opt/jellyfin-12.4/ATL.dll`) | Audio tags of archived audio (mirrors the server's own use) |
| Microsoft.AspNetCore.App | 10.0 | MIT | No (shared framework) | The loopback listener (Kestrel) |
| libfuse 3 (`libfuse.so.3`) | system | LGPL-2.1 | No (system package, loaded dynamically, Full mode only) | FUSE view |

## Build-time only (not shipped)
| Package | Version | Licence | Source of the licence |
|---|---|---|---|
| StyleCop.Analyzers | 1.2.0-beta.556 | MIT | nuspec |
| SerilogAnalyzer | 0.15.0 | Apache-2.0 | upstream LICENSE (github.com/Suchiman/SerilogAnalyzer) |
| SmartAnalyzers.MultithreadingAnalyzer | 1.1.31 | MIT | upstream LICENSE (github.com/smartanalyzers/MultithreadingAnalyzer) |

## Tests and tools (not shipped)
| Package | Version | Licence |
|---|---|---|
| xunit | 2.9.3 | Apache-2.0 |
| xunit.runner.visualstudio | 3.1.4 | Apache-2.0 |
| Microsoft.NET.Test.Sdk | 17.14.1 | MIT |
| Jellyfin.Controller / Jellyfin.Model (spike only) | 12.4.0 | GPL-3.0-only |

`src/ArchiveFolders.Probe` (T15 tool) uses only the library above.
