#!/usr/bin/env bash
# Builds the plugin package (JPRM layout: zip with meta.json) and a repository manifest in dist/.
#   scripts/package.sh [VERSION] [REPO_BASE_URL]
# Uses JPRM's own packaging and manifest code; the build itself is a single-worker publish of the
# plugin project only (JPRM 1.1's build step expects a .sln, rewrites project files and would
# publish the test projects too).
# NUGET_AUDIT=false skips the vulnerability lookup (the acceptance suite sets it for its repeated
# re-packaging, after T1 has built and audited the same packages; a brief NuGet outage otherwise
# fails the build through NU1900).
set -euo pipefail
cd "$(dirname "$0")/.."
VERSION="${1:-0.1.0.0}"
URL="${2:-http://127.0.0.1:8097}"
JPRM_PY="${JPRM_PY:-/var/tmp/jprm-venv/bin/python}"
"$JPRM_PY" -c "import jprm" 2>/dev/null || {
    echo "JPRM is needed: python3 -m venv /var/tmp/jprm-venv && /var/tmp/jprm-venv/bin/pip install jprm" >&2; exit 1; }

BIN="$(mktemp -d)"
trap 'rm -rf "$BIN"' EXIT
dotnet publish src/Jellyfin.Plugin.ArchiveFolders/Jellyfin.Plugin.ArchiveFolders.csproj -c Release -m:1 \
    --nologo -v quiet -p:Version="$VERSION" -p:AssemblyVersion="$VERSION" -p:FileVersion="$VERSION" -p:NuGetAudit="${NUGET_AUDIT:-true}" -o "$BIN" >&2

# The licence travels inside the package (GPL-3.0-only; Jellyfin's manifest has no licence field).
cp LICENSE "$BIN/LICENSE"

mkdir -p dist
rm -f dist/*.zip dist/*.md5sum dist/*.meta.json dist/manifest.json
ZIP="$("$JPRM_PY" -c "
import sys, jprm
print(jprm.package_plugin('src', version=sys.argv[1], binary_path=sys.argv[2], output='dist'))
" "$VERSION" "$BIN")"
"$JPRM_PY" -m jprm repo init dist/manifest.json >&2
"$JPRM_PY" -m jprm repo add --url "$URL" dist/manifest.json "$ZIP" >&2
echo "$ZIP"
