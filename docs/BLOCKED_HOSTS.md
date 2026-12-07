# Blocked hosts

| Host | Needed for | Workaround |
|------|-----------|------------|
| `nyc1.mirror.jellyfin.org`, `nyc2.mirror.jellyfin.org` | `repo.jellyfin.org` answers every package/file download (apt `.deb`, portable `.tar.xz`, ffmpeg) with a 302 to these mirrors, which are not on the allowlist (connection refused / no route). Package *indexes* load fine from repo.jellyfin.org. | jellyfin-ffmpeg 8.1.3-2 portable build taken from the GitHub release of `jellyfin/jellyfin-ffmpeg` (same file, sha256 checked against the GitHub asset digest). Jellyfin server 12.4 and jellyfin-web 12.4 built from the `v12.4` tags on GitHub (no release assets are published there). See `docs/ENVIRONMENT.md`. |
| `nodejs.org` (not tried; not on the list) | Node 24 required by jellyfin-web 12.4 (`engines.node >=24`); the image has Node 22. | `node-linux-x64@24` binary package from the npm registry. |

## Exact evidence (prebuilt Jellyfin server download, 2026-12-06)
Recorded output of the original attempts (session 1). `repo.jellyfin.org` itself is reachable
and answers with a 302; only the two mirror hosts it redirects to are blocked:

```
$ apt-get install jellyfin   (repo.jellyfin.org Debian repository)
E: Failed to fetch https://nyc2.mirror.jellyfin.org/files/debian/pool/main/j/jellyfin/jellyfin-server_12.4+deb12_amd64.deb  Unable to connect to nyc2.mirror.jellyfin.org:https:
E: Failed to fetch https://nyc1.mirror.jellyfin.org/files/debian/pool/main/j/jellyfin/jellyfin-web_12.4+deb12_all.deb  Could not connect to nyc1.mirror.jellyfin.org:443 (142.93.199.247). - connect (113: No route to host)

$ curl -L https://repo.jellyfin.org/files/server/linux/stable/v12.4/amd64/jellyfin_12.4-amd64.tar.xz
302 https://nyc2.mirror.jellyfin.org/files/server/linux/stable/v12.4/amd64/jellyfin_12.4-amd64.tar.xz
curl: (7) Failed to connect to nyc2.mirror.jellyfin.org port 443 after 220 ms: Couldn't connect to server
302 https://nyc1.mirror.jellyfin.org/files/ffmpeg/linux/8.x/8.1.3-2/amd64/jellyfin-ffmpeg_8.1.3-2_portable_linux64-gpl.tar.xz
curl: (7) Failed to connect to nyc1.mirror.jellyfin.org port 443 after 222 ms: Couldn't connect to server
```

Blocked hostnames, exactly: `nyc1.mirror.jellyfin.org`, `nyc2.mirror.jellyfin.org`.
No other host was blocked during the server download attempts. (The server had already been built
from source at `v12.4` into `/opt/jellyfin-12.4` before this section was written; the build survived
the container restart, so it does not need to be rebuilt.)

## 2026-12-07 11:32-~11:47 UTC: api.nuget.org unreachable (transient)
`api.nuget.org` (on the allowlist) refused connections on IPv4 and IPv6 (curl exit 7) for about
15 minutes, while GitHub, PyPI and repo.jellyfin.org answered. Restore's vulnerability audit
(NU1900, a warning treated as an error) then failed the build, so acceptance run 10 could not
package and was stopped. Nothing was worked around; I waited and benchmarked meanwhile. Reachable
again (HTTP 200) before run 10 was restarted.
- 2026-12-07 ~18:25 UTC: api.nuget.org unreachable again (`curl: (7) Failed to connect`), so the
  build's package audit failed (NU1900 as an error) in a trial run. Packages come from the local
  cache; nothing was changed to get around it. Official runs start only after
  `curl https://api.nuget.org/v3/index.json` answers.
