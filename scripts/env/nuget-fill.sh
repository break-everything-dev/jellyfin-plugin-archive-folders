#!/bin/bash
# Download nupkgs that NuGet failed to fetch (it cannot resume) into a local feed, resumably.
mkdir -p /tmp/nuget-local
for spec in "$@"; do
  id=$(echo "$spec" | sed -E 's/\.([0-9]+\.[0-9]+.*)$//'); ver=$(echo "$spec" | sed -E 's/^.*\.([0-9]+\.[0-9]+\.[0-9]+.*)$/\1/')
  # handle 4-part versions like 147.0.7690 or 60.1.0-alpha.356 robustly via regex on known shape
  lid=$(echo "$id" | tr 'A-Z' 'a-z')
  out=/tmp/nuget-local/$lid.$ver.nupkg
  [ -s "$out" ] && unzip -tq "$out" >/dev/null 2>&1 && { echo "have $out"; continue; }
  /tmp/fetch.sh "https://api.nuget.org/v3-flatcontainer/$lid/$ver/$lid.$ver.nupkg" "$out" && unzip -tq "$out" >/dev/null && echo "ok $id $ver" || echo "FAIL $id $ver"
done
