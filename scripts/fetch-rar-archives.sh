#!/usr/bin/env bash
# Fetches the RAR test archives the unit tests read (RarCollectionTests) into DIR.
#   scripts/fetch-rar-archives.sh DIR
# They are the test collection of SharpCompress (MIT licence, "Copyright (c) 2014 Adam Hathcock"),
# made with many versions of RAR, pinned to one commit. Nothing of it is kept in this repository.
set -euo pipefail
DIR="${1:?usage: fetch-rar-archives.sh DIR}"
COMMIT=bbe9e6a4479401c22e6e2c56499ee67b67a22f88
mkdir -p "$DIR"
git -C "$DIR" init -q
git -C "$DIR" config extensions.partialClone origin
git -C "$DIR" remote add origin https://github.com/adamhathcock/sharpcompress 2>/dev/null || true
git -C "$DIR" config remote.origin.promisor true
git -C "$DIR" config remote.origin.partialclonefilter blob:none
git -C "$DIR" sparse-checkout set --no-cone '/tests/TestArchives/Archives/Rar*' '/LICENSE*'
git -C "$DIR" fetch -q --depth 1 --filter=blob:none origin "$COMMIT"
git -C "$DIR" checkout -q FETCH_HEAD
echo "$DIR/tests/TestArchives/Archives"
