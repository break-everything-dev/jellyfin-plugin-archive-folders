# Dependencies and licences (R6.5)

Project licence: GPL-3.0-only, one licence for everything in this repository (owner decision 2026-12-09). `LICENSE` is the
unmodified GNU GPL version 3 text; the package carries it, the plugin description states it, and both
assemblies declare `GPL-3.0-only` (checked 2026-12-08, see the end of this file). Licences checked from the package nuspec files in the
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
| libfuse 3 (`libfuse3.so.3`) | system | LGPL-2.1 | No (system package, loaded dynamically, Full mode only) | FUSE view |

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
| Lib.Harmony (acceptance harness only: `scripts/acceptance/faulthook`, T17 fault injection in the test server through `DOTNET_STARTUP_HOOKS`; never referenced by the plugin) | 2.4.3 | MIT |

`src/ArchiveFolders.Probe` (T15 tool) uses only the library above.

## Decoders and readers: where the code comes from (kickoff 4, 2026-12-08)
Every reader and decoder in `src/ArchiveFolders.Core` was written for this project in this
repository (first commit c737431, 2026-12-06, then 61a4af1 for 7z and 57de1aa for RAR). As far as the
records show, none of it was copied or adapted from another code base: the history shows each
file appearing as new code. One caveat: the SharpCompress repository (MIT, source included) was
cloned on 2026-12-06, the same day, for its test archives (T15, `docs/TEST_DATA.md`). The project
records do not say whether its code was read while the readers were written, so that is
unverified. What each was written from:

| Code | Written from | Notes |
|---|---|---|
| Deflate (`Compression/Inflater.cs`, `Huffman.cs`, `BitReader.cs`, `DeflateCodec.cs`) | RFC 1951 (deflate) | Own design for the parts the spec does not cover: pausing at block boundaries and resuming from saved checkpoints (seeking). |
| gzip (`GzipHeader.cs`) | RFC 1952 | Concatenated members supported. |
| bzip2 (`Bzip2Codec.cs`, `HuffmanMsb.cs`, `MsbBitReader.cs`) | The bzip2 stream format as publicly described (block header, MTF/RLE stages, Huffman tables, BWT inverse); bzip2 has no formal specification | Faster block decoding added later (DECISIONS 2026-12-07); `bzip2 -dc` was used only as a reference for correctness and speed, not as source. |
| ZIP (`Formats/Zip/ZipFormat.cs`) | PKWARE APPNOTE.TXT (local/central headers, ZIP64, data descriptors, split archives) | Methods 0 and 8 only, with our deflate. |
| tar (`Formats/Tar/TarReader.cs`) | POSIX ustar and pax (IEEE 1003.1), GNU tar long-name and base-256 extensions | GNU sparse files are refused with a reason. |
| 7z headers (`Formats/SevenZip/SevenZipHeaderReader.cs` and siblings) | `7zFormat.txt` (7-Zip documentation) | Header parsing only; LZMA/LZMA2 decoding is SharpCompress's (`Lzma2ChunkCodec.cs` only finds LZMA2 chunk boundaries, from the LZMA2 chunk header layout). |
| RAR 4 / RAR 5 headers (`Formats/Rar/RarHeaderReader.cs`) | RarLab's published technical notes for RAR 4.x and RAR 5.0 | Headers and stored entries only; no unRAR code. Compressed RAR is decoded by the host's SharpCompress. |
| xz index (`XzIndex.cs`, `XzBlockCodec.cs`) | The .xz file format specification (Tukaani) | Finds blocks; blocks are decoded by SharpCompress. |
| zstd, LZMA, LZMA2, compressed RAR | **Not written here**: the server's own SharpCompress 0.50.4 (MIT; its RAR code carries the unRAR licence restriction, see the table above) | Loaded from the host; never bundled. |

What I cannot prove: the code was written by an AI model (Claude), whose training data includes
well-known open-source implementations of these formats (zlib, bzip2, 7-Zip, SharpCompress and
others). No file was produced by copying one, and none is a translation of one, but I cannot rule
out that some short routine resembles one of them closely. An owner who needs certainty for
licensing should run a code-similarity scan against those projects. Nothing in this repository has
been checked that way.

### Licence check (Stage 3, 2026-12-08)
- `LICENSE` begins "GNU GENERAL PUBLIC LICENSE / Version 3, 29 June 2007" (`head -3 LICENSE`).
- `src/build.yaml` description ends "Licence: GNU GPL version 3 (GPL-3.0-only)"; the package zip
  contains `LICENSE` (`scripts/package.sh` copies it; `src/build.yaml` lists it as an artifact).
- `Jellyfin.Plugin.ArchiveFolders.csproj` and `ArchiveFolders.Core.csproj` declare
  `PackageLicenseExpression` `GPL-3.0-only`.
- Jellyfin's plugin manifest format has no licence field, so the description carries it.
