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
