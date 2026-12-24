# Test data

## Generated (no licensing question)
- `scripts/make-fixtures.sh /tmp/jf-fixtures` - media generated with ffmpeg test sources, packed
  with zip 3.0, GNU tar, gzip, bzip2, xz, zstd 1.5.4, 7-Zip 26.02 (p7zip-full package), rar 7.01,
  and rar 6.24 (only for the RAR4 `.rar/.r00` variant, see DECISIONS.md).
  `rar` is commercial software with a trial period (docs/DEPENDENCIES.md); without it the RAR variants are
  skipped and listed in `SKIPPED.txt`, and the unit tests are run with `AF_NO_RAR=1`, as the CI does.
- `edge/` holds awkward and hostile archives, one of them with a name that looks like an ffprobe option (T7).

## RAR archives for the unit tests
`scripts/fetch-rar-archives.sh DIR` fetches the RAR files of the SharpCompress test collection (below, same
commit). `RarCollectionTests` reads them from `AF_RAR_ARCHIVES`.

## Third-party archives (T15) - fetched into /tmp at test time, never copied into the repository

| Source | Commit | Licence | Path used | Fetch |
|--------|--------|---------|-----------|-------|
| SharpCompress test collection, https://github.com/adamhathcock/sharpcompress | `bbe9e6a4479401c22e6e2c56499ee67b67a22f88` (2026-12-06) | MIT (`LICENSE` at repo root, "Copyright (c) 2014 Adam Hathcock"; checked by reading the file) | `tests/TestArchives/Archives` (260 files: rar, zip, 7z, tar, gz, bz2, xz, zst, split sets, plus formats out of scope: arj, arc, ace, zipx, lz, Z) | `git clone --depth 1 --filter=blob:none --sparse` + `git sparse-checkout set tests/TestArchives/Archives` into `/tmp/t15/sharpcompress` |
