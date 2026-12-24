#!/usr/bin/env bash
# Builds the plugin package (JPRM layout: zip with meta.json) and a repository manifest in dist/.
#   scripts/package.sh [VERSION] [REPO_BASE_URL]
# Uses JPRM's own packaging and manifest code; the build itself is a single-worker publish of the
# plugin project only (JPRM 1.1's build step expects a .sln, rewrites project files and would
# publish the test projects too).
# NUGET_AUDIT=false skips the vulnerability lookup (the acceptance suite sets it for its repeated
# re-packaging, after T1 has built and audited the same packages; a brief NuGet outage otherwise
# fails the build through NU1900).
# The build is repeatable and names its commit: no path of the machine it runs on gets into the DLLs
# (ContinuousIntegrationBuild), their version string carries the commit id, and the times in the zip
# are the commit's. The same commit and .NET SDK give the same zip anywhere. Releases are built by
# .github/workflows/release.yaml.
set -euo pipefail
export ContinuousIntegrationBuild="${ContinuousIntegrationBuild:-true}"
cd "$(dirname "$0")/.."
if [ -n "$(git status --porcelain -- src 2>/dev/null)" ]; then
    echo "Note: src/ has changes that are not committed; the package names the last commit but is not built from it." >&2
fi
VERSION="${1:-0.1.0.0}"
URL="${2:-http://127.0.0.1:8097}"
JPRM_PY="${JPRM_PY:-/var/tmp/jprm-venv/bin/python}"
"$JPRM_PY" -c "import jprm" 2>/dev/null || {
    echo "JPRM is needed: python3 -m venv /var/tmp/jprm-venv && /var/tmp/jprm-venv/bin/pip install jprm" >&2; exit 1; }

BIN="$(mktemp -d)"
trap 'rm -rf "$BIN"' EXIT
dotnet publish src/Jellyfin.Plugin.ArchiveFolders/Jellyfin.Plugin.ArchiveFolders.csproj -c Release -m:1 \
    --nologo -v quiet -p:Version="$VERSION" -p:AssemblyVersion="$VERSION" -p:FileVersion="$VERSION" -p:NuGetAudit="${NUGET_AUDIT:-true}" -o "$BIN" >&2

# The licence and the copyright notices travel inside the package (GPL-3.0-only; Jellyfin's manifest
# has no licence field).
cp LICENSE NOTICE "$BIN/"

mkdir -p dist
rm -f dist/*.zip dist/*.md5sum dist/*.meta.json dist/manifest.json dist/logo.png
ZIP="$("$JPRM_PY" -c "
import sys, jprm
print(jprm.package_plugin('src', version=sys.argv[1], binary_path=sys.argv[2], output='dist'))
" "$VERSION" "$BIN")"
"$JPRM_PY" - "$ZIP" "$(git log -1 --format=%ct 2>/dev/null || date +%s)" <<'PY'
# The zip again, in the same bytes every time: entries in name order, with the commit's time, not
# compressed (compressors differ between systems; it is half a megabyte).
import datetime, hashlib, json, sys, zipfile
path, when = sys.argv[1], datetime.datetime.fromtimestamp(int(sys.argv[2]), datetime.timezone.utc)
with zipfile.ZipFile(path) as z:
    files = {n: z.read(n) for n in sorted(z.namelist())}
meta = json.loads(files["meta.json"])
meta["timestamp"] = when.strftime("%Y-%m-%dT%H:%M:%SZ")
files["meta.json"] = (json.dumps(meta, sort_keys=True, indent=4) + "\n").encode()
with zipfile.ZipFile(path, "w", zipfile.ZIP_STORED) as z:
    for name, data in files.items():
        info = zipfile.ZipInfo(name, when.timetuple()[:6])
        info.create_system, info.external_attr = 3, 0o644 << 16
        z.writestr(info, data)
with open(path + ".meta.json", "wb") as f:
    f.write(files["meta.json"])
with open(path, "rb") as f, open(path + ".md5sum", "w") as out:
    out.write(f"{hashlib.md5(f.read()).hexdigest()} *{path.rsplit('/', 1)[-1]}\n")
PY
"$JPRM_PY" -m jprm repo init dist/manifest.json >&2
"$JPRM_PY" -m jprm repo add --url "$URL" dist/manifest.json "$ZIP" >&2

# The repository served at URL serves the logo too, and its manifest points there. A server
# fetches the image whenever the catalogue is refreshed until it has a copy; an address that does
# not answer keeps that refresh slow, and Jellyfin 12.4 then sometimes writes a plugin's old
# Disabled state back over an Enable (DECISIONS 2026-12-17). The published manifest at the
# repository root points at the copy on GitHub instead.
cp images/logo.png dist/logo.png
"$JPRM_PY" - "$URL" <<'PY'
import json, sys
path = "dist/manifest.json"
manifest = json.load(open(path))
for entry in manifest:
    entry["imageUrl"] = sys.argv[1].rstrip("/") + "/logo.png"
json.dump(manifest, open(path, "w"), indent=4)
PY
echo "$ZIP"
