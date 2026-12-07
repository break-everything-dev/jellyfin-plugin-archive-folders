#!/bin/bash
# Acceptance suite entry point (spec section 3, T1-T20, once per mode: T16).
# usage: scripts/acceptance/run.sh     results: artifacts/acceptance/summary.txt and results.json
# env:   JF_FIXTURES (/tmp/jf-fixtures), ACC_WORK (/var/tmp/acc), T15_DIR, ACC_CONFIGS
set -uo pipefail
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
mkdir -p "$ROOT/artifacts/acceptance"
python3 -u "$ROOT/scripts/acceptance/suite.py" "$@" 2>&1 | tee "$ROOT/artifacts/acceptance/run.log"
cat "$ROOT/artifacts/acceptance/summary.txt"
! grep -qE "^  T[0-9]+ +FAIL" "$ROOT/artifacts/acceptance/summary.txt"
