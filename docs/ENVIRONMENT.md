# Test environment

Recorded 2026-12-06 from the commands' own version output.

| Component | Version / location |
|---|---|
| Container OS | Debian GNU/Linux 12 (bookworm), **memory limit 6 GiB** (cgroup `memory.max`) |
| .NET | SDK 10.0.404, runtimes Microsoft.NETCore.App / AspNetCore.App 10.0.15 |
| Jellyfin server | 12.4, built from source: github.com/jellyfin/jellyfin tag `v12.4` = 83d0d0e7f76e23e2e085c8ff67d28b772d35967d, `dotnet publish -c Release` -> `/opt/jellyfin-12.4` (framework-dependent) |
| Jellyfin web | 12.4, built from source: github.com/jellyfin/jellyfin-web tag `v12.4` = 0a580ce8df89282dfd120b6d5efb8e106da23bd5 -> `/opt/jellyfin-web-12.4` (built with `taskset -c 0-2` and a 2 GB node heap to stay under the 6 GiB cap) |
| ffmpeg | jellyfin-ffmpeg 8.1.3-2 portable (GitHub release of jellyfin/jellyfin-ffmpeg), `/usr/lib/jellyfin-ffmpeg/ffmpeg` |
| Node / npm | node 24.23.0, npm 11.21.3 (npm registry package `node-linux-x64`, `/opt/node24/package`) |
| Python | 3.11.2 |
| Reference tools (T15) | 7-Zip 26.02, UNRAR 6.21, bsdtar 3.6.2 (libarchive 3.6.2), zstd 1.5.4 |
| Fixture tools | rar 7.01 (Debian non-free) + rar 6.24 for `-ma4` via `/opt/rarwrap/rar`; Info-ZIP zip 3.0; xz 5.4.1 |

Why from source: the prebuilt packages redirect to blocked mirrors (docs/BLOCKED_HOSTS.md).
NuGet packages for the server build were fetched resumably into a local feed (`/tmp/nuget-local`)
because large downloads were often cut off.

Test server: `scripts/acceptance/server.sh start <datadir> [plugin-dir]` runs
`dotnet /opt/jellyfin-12.4/jellyfin.dll` with its own data/config/cache/log directories on port 8096
(`--webdir /opt/jellyfin-web-12.4` when the web client is present, else `--nowebclient`).
Test libraries disable remote metadata providers (`scripts/acceptance/jf.py`, `add_library`).

Resource rules after an out-of-memory kill: one heavy job at a time, `dotnet ... -m:1`,
`NODE_OPTIONS=--max-old-space-size=2048`, xunit tests serial.
