# Benchmarks: read and seek times (archive library)

Measured 2026-12-07 in the sandbox (container limit 6 GiB), with the archive
library the plugin ships (commit of this report). These are the library's own times, which the
plugin adds on top of Jellyfin's work. End-to-end playback through a server is T3 (all variants
within targets, fixtures of a few MB); this table shows how the formats scale with one large file.

Media: one generated video (`ffmpeg testsrc2` + noise, 1080p H.264 17 Mb/s, 180 s, 387 MB), packed
with the standard tools by `/var/tmp/bench/make.sh` (copied below). Each run is one cold process:
`dotnet src/ArchiveFolders.Probe/bin/Release/net10.0/ArchiveFolders.Probe.dll bench <archive> "<entry>" "Bench (2024).mkv"`
(nested archives: entry `inner/Bench (2024).mkv`). It opens the archive, lists it, reads 64 KiB at
0 (first byte), then at 50%, 25%, 90% and 10% of the entry. Every read is compared with the
original file (all equal). Memory is the library's budget peak (cap 256 MB).

**Three runs per archive; median (min-max).** This machine is shared and noisy: single runs were up
to 3x slower. To rule out a code regression, a build from the first benchmark's commit (a146073)
and the current build were run alternately on tar.gz, zip-deflate and compressed RAR. Both showed
the same slow outliers and the same normal times. Raw runs: `docs/bench/2026-12-07-runs.jsonl`;
table: `python3 scripts/bench_table3.py docs/bench/2026-12-07-runs.jsonl`.

## After Stage 4 (2026-12-07, late; current build)

Same video and archives (regenerated with the make.sh below), same probe, three cold runs per
archive, medians. Raw runs: `docs/bench/2026-12-07-final-runs.jsonl`; tar.zst and compressed RAR
from four alternating rounds against the build before Stage 4
(`docs/bench/2026-12-07-zst-rar-alternating.jsonl`), because single runs on this machine varied
up to 7x (both builds gave the same medians). Before/after for each Stage 4 change:
`docs/bench/2026-12-07-stage4-*.jsonl` and DECISIONS.md.

| Archive | First byte (open+list+read) | Jump to 50% | Back to 25% | Jump to 90% | Back to 10% | Peak memory | Bytes equal | T3 target |
|---|---|---|---|---|---|---|---|---|
| zip-store / rar-store / nested zip, stored | 79-86 ms | <1 ms | <1 ms | <1 ms | <1 ms | 0 MB | True | met |
| zip-deflate.zip | 108 ms | 362 ms | 0.6 ms | 240 ms | 1.5 ms | 5.7 MB | True | met |
| tar-gz.tar.gz (nested in zip) | 747 (739) ms | 0.9 ms | 0.8 ms | 0.2 ms | 1.5 ms | 6.3 MB | True | met |
| tar-bz2.tar.bz2 | **25.5 s** (was 53.8 s) | 122 ms | 123 ms | 177 ms | 62 ms | 16.2 MB | True | **missed** (start) |
| tar-xz.tar.xz (16 blocks) | **200 ms** (was 6.5 s) | 94 ms | 147 ms | 153 ms | 79 ms | 36.2 MB | True | met |
| tar-zst.tar.zst | 769 ms | 158 ms | 98 ms | 264 ms | 47 ms | 130 MB | True | met |
| 7z-lzma.7z (LZMA2, resets every 128 MB) | 96 ms | **2.6 s** (was 8.3 s) | 4.0 s | 3.6 s | 1.3 s | 102 MB | True | **missed** (seek back) |
| rar-compressed.rar | 190 ms | 3.0 s | 1.6 s | 5.8 s | 641 ms | 108 MB | True | met |

- tar.bz2: listing a tar means decoding the whole file; the decoder is now faster than
  `bzip2 -dc` (30.5 s on the same file) but bzip2 decodes video at about 15 MB/s.
- tar.xz: this file was made with `xz -T4` (16 blocks). A one-block xz (single-threaded xz)
  still decodes from the start: about 6.5-10 s to the first byte on this file.
- 7z: a seek lands on the last dictionary reset before the target; 7-Zip writes them every
  4 x dictionary when it compresses with several threads (128 MB here). Going back to 25%
  (92 MB) still decodes from the start. One-thread 7z files have a single reset at the start.

## Before Stage 4 (2026-12-07, first benchmark)

| Archive | Stored | First byte (open+list+read) | Jump to 50% | Back to 25% | Jump to 90% | Back to 10% | Peak memory | Bytes equal | T3 target (median) |
|---|---|---|---|---|---|---|---|---|---|
| zip-store.zip | yes | 92 ms (81 ms-97 ms) | 0.0 ms (0.0 ms-0.4 ms) | 0.0 ms (0.0 ms-0.3 ms) | 0.0 ms (0.0 ms-0.6 ms) | 0.0 ms (0.0 ms-0.3 ms) | 0 MB | True | met |
| rar-store.rar | yes | 102 ms (94 ms-106 ms) | 0.0 ms (0.0 ms-0.7 ms) | 0.0 ms (0.0 ms-0.7 ms) | 0.0 ms (0.0 ms-0.7 ms) | 0.0 ms (0.0 ms-0.6 ms) | 0 MB | True | met |
| nested-zip-store--zip-store.zip | yes | 99 ms (83 ms-101 ms) | 0.0 ms (0.0 ms-0.7 ms) | 0.0 ms (0.0 ms-0.8 ms) | 0.0 ms (0.0 ms-0.8 ms) | 0.0 ms (0.0 ms-0.8 ms) | 0 MB | True | met |
| zip-deflate.zip | no | 115 ms (109 ms-122 ms) | 309 ms (298 ms-462 ms) | 0.5 ms (0.5 ms-0.8 ms) | 232 ms (217 ms-299 ms) | 1.7 ms (1.3 ms-2.1 ms) | 5.7 MB | True | met |
| tar-gz.tar.gz | no | 792 ms (709 ms-962 ms) | 1.9 ms (1.7 ms-2.0 ms) | 0.7 ms (0.7 ms-0.8 ms) | 0.2 ms (0.2 ms-0.3 ms) | 1.9 ms (1.4 ms-2.1 ms) | 6.3 MB | True | met |
| nested-zip-store--tar-gz.zip | no | 861 ms (821 ms-2.8 s) | 1.8 ms (1.6 ms-3.4 ms) | 0.9 ms (0.7 ms-1.2 ms) | 0.2 ms (0.2 ms-0.4 ms) | 1.3 ms (1.3 ms-2.7 ms) | 6.3 MB | True | met |
| tar-bz2.tar.bz2 | no | 53.8 s (53.7 s-60.0 s) | 243 ms (242 ms-246 ms) | 246 ms (244 ms-251 ms) | 380 ms (363 ms-420 ms) | 121 ms (121 ms-135 ms) | 13.6 MB | True | **missed** |
| tar-xz.tar.xz | no | 6.5 s (6.5 s-6.8 s) | 2.6 s (2.5 s-2.6 s) | 1.2 s (1.2 s-1.3 s) | 2.6 s (2.6 s-2.9 s) | 410 ms (405 ms-417 ms) | 36 MB | True | **missed** |
| tar-zst.tar.zst | no | 743 ms (726 ms-784 ms) | 164 ms (163 ms-218 ms) | 90 ms (88 ms-135 ms) | 233 ms (210 ms-260 ms) | 40 ms (39 ms-40 ms) | 130 MB | True | met |
| 7z-lzma.7z | no | 107 ms (105 ms-112 ms) | 8.3 s (8.1 s-8.9 s) | 4.0 s (3.8 s-4.0 s) | 7.0 s (6.5 s-7.5 s) | 1.3 s (1.2 s-1.3 s) | 102 MB | True | **missed** |
| rar-compressed.rar | no | 219 ms (189 ms-219 ms) | 2.9 s (2.9 s-2.9 s) | 1.5 s (1.5 s-1.5 s) | 2.3 s (2.3 s-2.3 s) | 610 ms (610 ms-612 ms) | 108 MB | True | met |

33 runs, 3 per archive.

T3 targets: stored entries start and seek within 1 s. Compressed entries start within 3 s and seek
back to an already-played position within 2 s. Forward jumps into unplayed compressed data have
no target, but they are shown.

## What the numbers mean
- **Stored** (zip, rar, nested stored): reads are offset arithmetic, sub-millisecond, no memory.
- **deflate / gzip:** seek points every 2 MB of output (~32 KB each). Seeking back is
  instant; a forward jump decodes up to the target (zip-deflate: 309 ms to 50%). For tar.gz, the
  listing pass already decodes the whole stream and leaves seek points behind, so later seeks are
  instant. The ~0.8 s first byte is mostly that listing.
- **zstd:** decodes fast (restart from the start, ~2.5 GB/s here). The 130 MB peak is the
  `--long=27` window this archive was made with.
- **bzip2 (missed):** seeks are fine (block seek points), but listing a tar.bz2 means decoding it
  all, and my own bzip2 decoder runs at ~7 MB/s: 54 s for 387 MB. It needs optimising (or a faster
  host decoder) before tar.bz2 is usable at scale.
- **xz (missed):** restarts from the start for every seek it cannot serve from a live session
  (no seek points; xz blocks could provide them when the archive has several). The first byte
  is 6.5 s because listing decodes the whole stream (~60 MB/s).
- **7z LZMA2 (missed):** solid stream, restarts from the start, ~47 MB/s via the host
  SharpCompress. Seeking back to 25% of a 387 MB file takes 4.0 s. Buffering the decoder's
  input made it 4.4× faster than the first measurement (36.5 s to 50%). LZMA2 chunk boundaries
  with dictionary resets could serve as seek points; not done.
- **RAR compressed:** restarts from the start (~130 MB/s), within the targets for this size.
  Larger files will miss them proportionally (about 1.5 s per 200 MB to seek back).

Times scale with entry size for every restart-from-start format (xz, zstd, 7z, compressed RAR):
a 4 GB film in 7z LZMA2 would need ~40 s to seek back to its middle. Per A9 this is the price of
having no disk cache (R5.4 forbids a default-on one; an opt-in cache is not built).

## make.sh
```sh
#!/bin/bash
# Bench data: one ~400 MB generated video packed in every format. Sequential, capped threads.
set -e
cd /var/tmp/bench
FF=/usr/lib/jellyfin-ffmpeg/ffmpeg
[ -f "Bench (2024).mkv" ] || taskset -c 0-3 $FF -loglevel error -f lavfi -i "testsrc2=size=1920x1080:rate=30,noise=alls=20:allf=t" \
  -f lavfi -i "sine=frequency=440:sample_rate=48000" -t 180 -c:v libx264 -preset veryfast -b:v 17M -maxrate 17M -bufsize 34M \
  -threads 4 -c:a aac -b:a 128k "Bench (2024).mkv"
ls -la "Bench (2024).mkv"
mkdir -p src && ln -f "Bench (2024).mkv" "src/Bench (2024).mkv"
cd src
[ -f ../zip-store.zip ] || zip -q -0 ../zip-store.zip "Bench (2024).mkv"
[ -f ../zip-deflate.zip ] || zip -q -6 ../zip-deflate.zip "Bench (2024).mkv"
[ -f ../tar-gz.tar.gz ] || tar -czf ../tar-gz.tar.gz "Bench (2024).mkv"
[ -f ../tar-bz2.tar.bz2 ] || tar -cjf ../tar-bz2.tar.bz2 "Bench (2024).mkv"
[ -f ../tar-xz.tar.xz ] || tar -cf - "Bench (2024).mkv" | xz -6 -T4 > ../tar-xz.tar.xz
[ -f ../tar-zst.tar.zst ] || tar -cf - "Bench (2024).mkv" | zstd -q -T4 -19 --long=27 > ../tar-zst.tar.zst
[ -f ../7z-lzma.7z ] || taskset -c 0-3 7z a -bd -mx=5 -mmt=4 ../7z-lzma.7z "Bench (2024).mkv" > /dev/null
[ -f ../rar-store.rar ] || /opt/rarwrap/rar a -idq -m0 ../rar-store.rar "Bench (2024).mkv"
[ -f ../rar-compressed.rar ] || /opt/rarwrap/rar a -idq -m3 -mt4 ../rar-compressed.rar "Bench (2024).mkv"
cd ..
mkdir -p nest && cp zip-store.zip nest/inner.zip
[ -f nested-zip-store--zip-store.zip ] || (cd nest && zip -q -0 ../nested-zip-store--zip-store.zip inner.zip)
cp tar-gz.tar.gz nest/inner.tar.gz
[ -f nested-zip-store--tar-gz.zip ] || (cd nest && zip -q -0 ../nested-zip-store--tar-gz.zip inner.tar.gz)
rm -rf nest
ls -la /var/tmp/bench
echo DONE
```

## T12 scale (library level)
- **Stored archive larger than 4 GiB:** a sparse 4.5 GiB file with random markers at 0, 1 MiB,
  4 GiB − 3, 4 GiB + 12345 and the end, wrapped in a hand-built stored ZIP64 (`/var/tmp/t12/make_big.py`).
  `7z t` reports "Everything is Ok". Bench: first byte 88 ms, all seeks under 1 ms, bytes equal.
  SHA-256 of the whole entry read through the library equals `sha256sum` of the original
  (FB2D90E6…D0D2). The full 4.5 GiB read took 8 s.
- **500 small archives in one directory:** listed, opened and every entry read and hashed in 230 ms
  total (`ArchiveFolders.Probe <dir>`); all 500 equal to Python's `zipfile`.
