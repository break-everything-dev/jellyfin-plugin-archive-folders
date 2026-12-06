# Decisions log

- 2026-12-06 Target Jellyfin 12.4 (latest stable tag `v12.4`, commit 83d0d0e7), NuGet `Jellyfin.Controller`/`Jellyfin.Model` 12.4.0, `net10.0`.
- 2026-12-06 Server and web client built from source at `v12.4` because the binary mirrors are blocked (docs/BLOCKED_HOSTS.md). jellyfin-ffmpeg 8.1.3-2 (the package 12.4 recommends) from its GitHub release.
- 2026-12-06 `rar` 7.01 (Debian non-free) cannot write RAR4; the fixture script's `rar-multivolume-old` variant needs `-ma4`. A wrapper (`/opt/rarwrap/rar`) sends only `-ma4` invocations to rar 6.24 from rarlab.com, everything else to rar 7.01. With it nothing in `SKIPPED.txt`.
