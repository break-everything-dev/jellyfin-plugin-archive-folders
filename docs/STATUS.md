# Status

Last updated: 2026-12-06 (session 1, after a connection drop; resumed from this file)

## Phase
Phase 0 (environment) still blocked on the slow network (server build); Phase 1 research largely
done from source; Phase 2 (host-independent archive library) under way in parallel.

## Task list
- [x] P0 Confirm sandbox (dotnet 10.0.404 / runtime 10.0.15, ffmpeg 5.1.9 system, sudo ok)
- [x] P0 Latest stable Jellyfin = v12.4 (tag 83d0d0e7), NuGet Jellyfin.Controller 12.4.0, net10.0
- [x] P0 jellyfin-ffmpeg 8.1.3-2 in /usr/lib/jellyfin-ffmpeg (GitHub release, sha256 checked)
- [ ] P0 Server 12.4 built from source -> /opt/jellyfin-12.4. Restore keeps failing on big nupkgs;
      they are fetched resumably by `/tmp/dl.py --nuget Id Ver ...` into /tmp/nuget-local and
      restore uses `--configfile /tmp/nuget-local.config`. Still missing: SkiaSharp*, PDFium*,
      SQLitePCLRaw.lib.e_sqlite3, prometheus-net, Microsoft.Extensions.Caching.Abstractions/Configuration.Binder 10.0.14.
- [ ] P0 jellyfin-web 12.4 from source (node 24 tarball downloaded: /tmp/node24.tgz)
- [x] P0 Fixtures: nothing skipped (PATH=/opt/rarwrap:$PATH scripts/make-fixtures.sh /tmp/jf-fixtures); treeguard OK
- [x] P0 T15 archives: SharpCompress test collection in /tmp/t15/sharpcompress (docs/TEST_DATA.md)
- [ ] P0 Baseline server run + docs/ENVIRONMENT.md
- [~] P1 Research answers (source-read, line refs collected; write docs/RESEARCH_ANSWERS.md)
- [~] P1 Spike in spike/ArchiveSpike (builds; not yet run - needs the server)
- [ ] P1 ADR 0001 + gate decision + BLOCKERS.md
- [~] P2 Core library src/ArchiveFolders.Core: done = byte sources, split concat, managed inflater with
      seek points, gzip, own bzip2 (block seek points), xz/zstd via host SharpCompress, memory budget,
      zip (stored/deflate/zip64/split offsets), tar (ustar/gnu/pax), tar.{gz,bz2,xz,zst}, single files.
      20 unit tests pass. Next: 7z, RAR (own header parser for stored; host SharpCompress for compressed),
      split-set detection, virtual tree (name mapping, nesting, depth limit, hostile names), edge/ tests, T15 runner.

## In doubt / findings so far
- Source reading strongly suggests R4 cannot be met with public APIs only (Jellyfin 12.4 binds
  "local item" to "bytes at a real path"; non-file items lose probing in scans, NFO/local images,
  external subtitles, trickplay (TrickplayManager.cs:409), download (Video.CanDownload = IsFileProtocol),
  and are never removed by the server (Folder.cs CanDelete check) -> R5.3 orphans). Spike must confirm.
- Decision pending owner view (SPEC_QUESTIONS): if the gate fails, I continue the unblocked
  host-independent library (spec section 4 "finish everything else") but no plugin feature work.
- SharpCompress RAR code carries the unRAR licence -> never bundled; host copy used.

## Where things are
- Server source: /tmp/src/jellyfin (v12.4), web: /tmp/src/jellyfin-web, template: /tmp/src/template
- Fixtures: /tmp/jf-fixtures ; T15: /tmp/t15/sharpcompress ; rar wrapper: /opt/rarwrap
- Downloader: /tmp/dl.py ; local NuGet feed: /tmp/nuget-local
