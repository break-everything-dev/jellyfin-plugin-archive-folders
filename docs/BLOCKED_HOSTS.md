# Blocked hosts

| Host | Needed for | Workaround |
|------|-----------|------------|
| `nyc1.mirror.jellyfin.org`, `nyc2.mirror.jellyfin.org` | `repo.jellyfin.org` answers every package/file download (apt `.deb`, portable `.tar.xz`, ffmpeg) with a 302 to these mirrors, which are not on the allowlist (connection refused / no route). Package *indexes* load fine from repo.jellyfin.org. | jellyfin-ffmpeg 8.1.3-2 portable build taken from the GitHub release of `jellyfin/jellyfin-ffmpeg` (same file, sha256 checked against the GitHub asset digest). Jellyfin server 12.4 and jellyfin-web 12.4 built from the `v12.4` tags on GitHub (no release assets are published there). See `docs/ENVIRONMENT.md`. |
| `nodejs.org` (not tried; not on the list) | Node 24 required by jellyfin-web 12.4 (`engines.node >=24`); the image has Node 22. | `node-linux-x64@24` binary package from the npm registry. |
