# Decisions log

- 2026-12-06 Target Jellyfin 12.4 (latest stable tag `v12.4`, commit 83d0d0e7), NuGet `Jellyfin.Controller`/`Jellyfin.Model` 12.4.0, `net10.0`.
- 2026-12-06 Server and web client built from source at `v12.4` because the binary mirrors are blocked (docs/BLOCKED_HOSTS.md). jellyfin-ffmpeg 8.1.3-2 (the package 12.4 recommends) from its GitHub release.
- 2026-12-06 `rar` 7.01 (Debian non-free) cannot write RAR4; the fixture script's `rar-multivolume-old` variant needs `-ma4`. A wrapper (`/opt/rarwrap/rar`) sends only `-ma4` invocations to rar 6.24 from rarlab.com, everything else to rar 7.01. With it nothing in `SKIPPED.txt`.
- 2026-12-06 Compressed RAR and 7z LZMA/LZMA2 decode through the host's SharpCompress 0.50.4 (shipped with Jellyfin 12.4); nothing of it is bundled (its RAR code carries the unRAR licence restriction, R6.5). RAR and 7z headers and stored entries are parsed by our own code.
- 2026-12-06 Test libraries disable remote providers by listing only local fetchers in TypeOptions (an empty list means "all enabled" in 12.4, ProviderManager.cs:563).
- 2026-12-06 **Gate failed** (ADR 0001, BLOCKERS.md): downloads, trickplay, local metadata, off-server direct play and R5.3 removal are bound to real file paths in 12.4. Plugin feature work stopped; the host-independent library is completed (SPEC_QUESTIONS 1).
- 2026-12-06 Tar hard links to earlier entries of the same archive are files with the target's bytes (what extraction to a folder gives, R4.1); symlinks stay ignored (R5.5).
- 2026-12-06 A numbered split set whose joined name has no archive suffix (`name.split.001`...) is identified by content; its folder is the joined name minus its last extension. RAR pieces are volumes only if each starts with a RAR signature, otherwise one byte-split archive.
- 2026-12-06 After an out-of-memory kill: one heavy job at a time, `dotnet -m:1`, node heap 2 GB, xunit serial.
- 2026-12-07 Owner decision received (spec section 1a): one plugin, Basic and Full modes. No `/dev/fuse` and no `fusermount3` in the sandbox, so Full-mode tests are reported "not run" (T16).
- 2026-12-07 ADR 0002 (Basic mode): item paths point at a plugin-owned listener on 127.0.0.1 with a stored port and secret token, so server port/base-URL changes touch no item (R7.6; SPEC_QUESTIONS 3). Mirrored features (episode numbers, audio tags, external streams, images, local artwork, NFO, trickplay) each run behind a guard that turns that feature off alone (R7.5).
