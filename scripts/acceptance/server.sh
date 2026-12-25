#!/bin/bash
# Start/stop a throwaway Jellyfin for tests.
# usage: server.sh start <datadir> [plugin-dir-to-install]   |   server.sh stop <datadir>
# Env: JF_BIN (default /opt/jellyfin-12.4), JF_WEB (default /opt/jellyfin-web-12.4 if present), JF_PORT (8096)
set -euo pipefail
cmd=$1; data=$2
JF_BIN=${JF_BIN:-/opt/jellyfin-12.4}
JF_WEB=${JF_WEB:-/opt/jellyfin-web-12.4}
FFMPEG=${FFMPEG:-/usr/lib/jellyfin-ffmpeg/ffmpeg}
case "$cmd" in
  start)
    mkdir -p "$data"/{data,config,cache,log}
    if [ -n "${3:-}" ]; then
      mkdir -p "$data/data/plugins"
      rm -rf "$data/data/plugins/ArchiveFolders"
      cp -r "$3" "$data/data/plugins/ArchiveFolders"
    fi
    web=(--nowebclient)
    [ -f "$JF_WEB/index.html" ] && web=(--webdir "$JF_WEB")
    nohup dotnet "$JF_BIN/jellyfin.dll" --datadir "$data/data" --configdir "$data/config" \
      --cachedir "$data/cache" --logdir "$data/log" --ffmpeg "$FFMPEG" "${web[@]}" \
      > "$data/stdout.log" 2>&1 &
    echo $! > "$data/pid"
    for _ in $(seq 1 120); do
      curl -sf --max-time 5 "http://localhost:${JF_PORT:-8096}/System/Info/Public" >/dev/null && { echo "server up (pid $(cat "$data/pid"))"; exit 0; }
      kill -0 "$(cat "$data/pid")" 2>/dev/null || { echo "server died"; tail -30 "$data/stdout.log"; exit 1; }
      sleep 1
    done
    echo "server did not come up"; exit 1 ;;
  stop)
    [ -f "$data/pid" ] && kill "$(cat "$data/pid")" 2>/dev/null || true
    for _ in $(seq 1 30); do kill -0 "$(cat "$data/pid" 2>/dev/null)" 2>/dev/null || exit 0; sleep 1; done
    kill -9 "$(cat "$data/pid")" 2>/dev/null || true ;;
esac
