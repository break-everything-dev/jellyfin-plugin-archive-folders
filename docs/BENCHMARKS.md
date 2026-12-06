# Benchmarks: read and seek times (library level)

Measured 2026-12-06 in the sandbox (container limit 6 GiB). There is no plugin, so these
are the archive library's own times. They are what a plugin would add on top of Jellyfin's own
work, not end-to-end playback times through a server (T3 itself cannot run, see BLOCKERS.md).

Media: one generated video (`ffmpeg testsrc2` + noise, 1080p H.264 17 Mb/s, 180 s, 387 MB), packed
with the standard tools by `/var/tmp/bench/make.sh` (copied below). Each line is one cold process:
`dotnet src/ArchiveFolders.Probe/bin/Release/net10.0/ArchiveFolders.Probe.dll bench <archive> "<entry>" "Bench (2024).mkv"`.
It opens the archive, lists it, reads 64 KiB at 0 (first byte), then at 50%, 25%, 90% and 10% of
the entry. Every read is compared with the original file (all equal). Memory is the library's
budget peak (cap 256 MB). Table rendered by `scripts/bench_table.py`.

| Archive | Stored | First byte (open+list+read) | Jump to 50% | Back to 25% | Jump to 90% | Back to 10% | Peak memory | Bytes equal | T3 target |
|---|---|---|---|---|---|---|---|---|---|
| zip-store.zip | yes | 76 ms | 0 ms | 0 ms | 0 ms | 0 ms | 0 MB | True | met |
| rar-store.rar | yes | 80 ms | 0 ms | 0 ms | 0 ms | 0 ms | 0 MB | True | met |
| nested-zip-store--zip-store.zip | yes | 69 ms | 0 ms | 0 ms | 0 ms | 0 ms | 0 MB | True | met |
| zip-deflate.zip | no | 87 ms | 342 ms | 0.6 ms | 285 ms | 1.5 ms | 5.7 MB | True | met |
| tar-gz.tar.gz | no | 748 ms | 1.6 ms | 0.5 ms | 0.2 ms | 1.5 ms | 6.3 MB | True | met |
| nested-zip-store--tar-gz.zip | no | 765 ms | 2.1 ms | 0.6 ms | 0.2 ms | 2.1 ms | 6.3 MB | True | met |
| tar-bz2.tar.bz2 | no | 53,162 ms | 248 ms | 248 ms | 369 ms | 130 ms | 13.6 MB | True | **missed** |
| tar-xz.tar.xz | no | 6,040 ms | 2,426 ms | 1,207 ms | 2,621 ms | 410 ms | 36 MB | True | **missed** |
| tar-zst.tar.zst | no | 670 ms | 127 ms | 81 ms | 195 ms | 36 ms | 130 MB | True | met |
| 7z-lzma.7z | no | 86 ms | 8,180 ms | 3,942 ms | 6,858 ms | 1,269 ms | 102 MB | True | **missed** |
| rar-compressed.rar | no | 199 ms | 2,878 ms | 1,459 ms | 2,285 ms | 611 ms | 108 MB | True | met |

T3 targets: stored entries start and seek within 1 s. Compressed entries start within 3 s and seek
back to an already-played position within 2 s. Forward jumps into unplayed compressed data have
no target, but they are shown.

## What the numbers mean
- **Stored** (zip, rar, nested stored): reads are offset arithmetic, sub-millisecond, no memory.
- **deflate / gzip:** seek points every 2 MB of output (~32 KB each). Seeking back is
  instant; a forward jump decodes up to the target (zip-deflate: 342 ms to 50%). For tar.gz, the
  listing pass already decodes the whole stream and leaves seek points behind, so later seeks are
  instant. The ~750 ms first byte is that listing, which a plugin would do once at scan time.
- **zstd:** decodes fast (restart from the start, ~2.5 GB/s here). The 130 MB peak is the
  `--long=27` window this archive was made with.
- **bzip2 (missed):** seeks are fine (block seek points), but listing a tar.bz2 means decoding it
  all, and my own bzip2 decoder runs at ~7 MB/s: 53 s for 387 MB. It needs optimising (or a faster
  host decoder) before tar.bz2 is usable at scale.
- **xz (missed):** restarts from the start for every seek it cannot serve from a live session
  (no seek points; xz blocks could provide them when the archive has several). The first byte
  is 6 s because listing decodes the whole stream (~64 MB/s).
- **7z LZMA2 (missed):** solid stream, restarts from the start, ~47 MB/s via the host
  SharpCompress. Seeking back to 25% of a 387 MB file takes 3.9 s. Buffering the decoder's
  input made it 4.4× faster than the first measurement (36.5 s to 50%). LZMA2 chunk boundaries
  with dictionary resets could serve as seek points; not done.
- **RAR compressed:** restarts from the start (~130 MB/s), within the targets for this size.
  Larger files will miss them proportionally (about 1.5 s per 200 MB to seek back).

Times scale with entry size for every restart-from-start format (xz, zstd, 7z, compressed RAR):
a 4 GB film in 7z LZMA2 would need ~40 s to seek back to its middle. Per A9 this is the price of
having no disk cache. An opt-in cache would remove it, but it is not built (no plugin).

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
