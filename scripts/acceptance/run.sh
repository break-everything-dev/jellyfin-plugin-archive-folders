#!/bin/bash
# Acceptance suite entry point (spec section 3, T1-T15).
#
# Phase 1 gate failed (docs/BLOCKERS.md): there is no plugin, so no plugin package exists in dist/.
# Every test that needs the plugin is reported as FAIL ("a test that cannot run counts as failing").
# What can run without a plugin still runs, and its outcome is printed as context, never as a pass.
#
# usage: scripts/acceptance/run.sh   (env: JF_FIXTURES=/tmp/jf-fixtures, T15_DIR=<SharpCompress Archives dir>)
set -uo pipefail
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
FIX=${JF_FIXTURES:-/tmp/jf-fixtures}
T15_DIR=${T15_DIR:-/tmp/t15/sharpcompress/tests/TestArchives/Archives}
OUT="$ROOT/artifacts/acceptance"
mkdir -p "$OUT"
SUMMARY="$OUT/summary.txt"
: > "$SUMMARY"
pass=0; fail=0
result() { # id verdict text
  printf '%-4s %-4s %s\n' "$1" "$2" "$3" | tee -a "$SUMMARY"
  if [ "$2" = PASS ]; then pass=$((pass + 1)); else fail=$((fail + 1)); fi
}
info() { printf '       %s\n' "$1" | tee -a "$SUMMARY"; }

PLUGIN_ZIP=$(ls "$ROOT"/dist/*.zip 2>/dev/null | head -1)
NOPLUGIN="cannot run: no plugin package in dist/ (Phase 1 gate failed, docs/BLOCKERS.md)"

# T1: build, unit tests, package, install through the manifest.
build_log="$OUT/build.log"
( cd "$ROOT/src" && dotnet build Jellyfin.Plugin.ArchiveFolders.slnx -c Release -m:1 ) > "$build_log" 2>&1
build_rc=$?
warnings=$(grep -oE '[0-9]+ Warning\(s\)' "$build_log" | tail -1 | grep -oE '^[0-9]+')
( cd "$ROOT/src" && dotnet test ArchiveFolders.Core.Tests/ArchiveFolders.Core.Tests.csproj -c Release --no-build ) > "$OUT/unit.log" 2>&1
unit_rc=$?
unit_line=$(grep -E "Passed!|Failed!" "$OUT/unit.log" | tail -1 | sed 's/, Duration.*//')
if [ -z "$PLUGIN_ZIP" ]; then
  result T1 FAIL "no plugin package or manifest to install through ($NOPLUGIN)"
else
  result T1 FAIL "plugin package present but install-through-manifest test is not implemented"
fi
info "build exit $build_rc, warnings ${warnings:-?}; unit tests (library): ${unit_line:-none} (exit $unit_rc)"

for t in T2 T3; do result $t FAIL "$NOPLUGIN"; done

# T4: treeguard after the whole suite; the suite did not run, so only the current state is shown.
result T4 FAIL "$NOPLUGIN (the suite did not run, so 'untouched after the suite' is not shown)"
for tree in plain archived edge; do
  info "$(python3 "$ROOT/scripts/treeguard.py" verify "$FIX/$tree" "$FIX/snapshots/$tree.json" 2>&1 | tail -1)"
done

for t in T5 T6 T7 T8 T9 T10 T11 T12 T13 T14; do result $t FAIL "$NOPLUGIN"; done

# T15 at plugin level cannot run; the library-level comparison runs and is shown as context.
result T15 FAIL "$NOPLUGIN; library-level run below"
if [ -d "$T15_DIR" ]; then
  python3 "$ROOT/scripts/t15/run.py" "$T15_DIR" "$ROOT/src/ArchiveFolders.Probe/bin/Release/net10.0/ArchiveFolders.Probe.dll" "$OUT/T15_RESULTS.md" > "$OUT/t15.log" 2>&1
  info "library level: $(tail -1 "$OUT/t15.log") (details $OUT/T15_RESULTS.md)"
else
  info "library level: T15 archives not found at $T15_DIR (see docs/TEST_DATA.md to fetch them)"
fi

echo "PASSED $pass  FAILED $fail  (of $((pass + fail)))" | tee -a "$SUMMARY"
[ "$fail" -eq 0 ]
