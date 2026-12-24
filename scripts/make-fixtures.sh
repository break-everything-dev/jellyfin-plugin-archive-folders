#!/usr/bin/env bash
# Build the test media for the acceptance suite.
#
#   scripts/make-fixtures.sh [OUTPUT_DIR]     (default: /tmp/jf-fixtures)
#
# Produces three trees:
#   plain/               ordinary folders - the CONTROL library
#   archived/<variant>/  the same content, with each folder packed into one
#                        archive of that variant (zip-store, tar-gz, rar-store...)
#                        and nested-* variants with archives inside archives
#   edge/                awkward and hostile archives
# plus snapshots/ with a treeguard snapshot of every tree.
#
# The rule being tested: an archive "Name.ext" must look exactly like the folder
# "Name" holding the archive's entries; a single compressed file "movie.mkv.gz"
# must look exactly like "movie.mkv".
#
# A variant whose tool is missing is skipped with a warning and listed in
# SKIPPED.txt. The acceptance suite must treat a skipped mandatory variant as a
# failure of the environment, not silently pass.
set -euo pipefail

OUT="${1:-/tmp/jf-fixtures}"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SECONDS_PER_CLIP="${CLIP_SECONDS:-30}"

# rar 7 cannot write RAR4 (rar-multivolume-old); a wrapper that sends -ma4 to rar 6 is used when
# present (DECISIONS 2026-12-06).
[ -x /opt/rarwrap/rar ] && PATH="/opt/rarwrap:$PATH"

have() { command -v "$1" >/dev/null 2>&1; }
warn() { echo "WARN: $*" >&2; echo "$*" >> "$OUT/SKIPPED.txt"; }

have ffmpeg || { echo "ffmpeg is required to generate test media" >&2; exit 1; }
have python3 || { echo "python3 is required" >&2; exit 1; }

rm -rf "$OUT"
mkdir -p "$OUT/plain" "$OUT/archived" "$OUT/edge" "$OUT/snapshots"
OUT="$(cd "$OUT" && pwd)"
: > "$OUT/SKIPPED.txt"

VCODEC=(-c:v mpeg4 -q:v 5)
if ffmpeg -hide_banner -encoders 2>/dev/null | grep -q libx264; then
    VCODEC=(-c:v libx264 -preset veryfast -crf 30 -pix_fmt yuv420p -g 48)
fi

video() { # video OUTPUT TITLE TONE_HZ [chapters]
    mkdir -p "$(dirname "$1")"
    local meta=()
    if [ "${4:-}" = chapters ]; then
        # Three named chapters, so chapter lists and chapter images are compared too (T2).
        local third=$(( SECONDS_PER_CLIP * 1000 / 3 ))
        local ffmeta="$OUT/.chapters.txt"
        printf ';FFMETADATA1\n' > "$ffmeta"
        for i in 0 1 2; do
            printf '[CHAPTER]\nTIMEBASE=1/1000\nSTART=%d\nEND=%d\ntitle=Part %d\n' \
                $(( i * third )) $(( (i + 1) * third )) $(( i + 1 )) >> "$ffmeta"
        done
        meta=(-f ffmetadata -i "$ffmeta" -map 0:v -map 1:a -map_chapters 2)
    fi
    ffmpeg -hide_banner -loglevel error -y \
        -f lavfi -i "testsrc2=size=320x180:rate=24" \
        -f lavfi -i "sine=frequency=$3:sample_rate=48000" \
        "${meta[@]}" \
        -t "$SECONDS_PER_CLIP" "${VCODEC[@]}" -c:a aac -b:a 96k \
        -metadata title="$2" "$1"
}
audio() { # audio OUTPUT TITLE TRACK TONE_HZ
    mkdir -p "$(dirname "$1")"
    ffmpeg -hide_banner -loglevel error -y \
        -f lavfi -i "sine=frequency=$4:sample_rate=44100" -t 20 -c:a flac \
        -metadata title="$2" -metadata artist="Test Artist" \
        -metadata album="Test Album" -metadata track="$3" -metadata date=2021 "$1"
}
subtitle() {
    printf '1\n00:00:01,000 --> 00:00:04,000\nFirst line\n\n2\n00:00:30,000 --> 00:00:34,000\nSecond line\n' > "$1"
}

image() { # image OUTPUT - a small still, used as local artwork
    mkdir -p "$(dirname "$1")"
    ffmpeg -hide_banner -loglevel error -y -f lavfi -i "testsrc2=size=200x300:rate=1" -frames:v 1 "$1"
}

echo "Generating control library..."
P="$OUT/plain"
video    "$P/Movies/Big Buck Test (2008)/Big Buck Test (2008).mkv" "Big Buck Test" 440 chapters
subtitle "$P/Movies/Big Buck Test (2008)/Big Buck Test (2008).en.srt"
video    "$P/Movies/Sintel Test (2010)/Sintel Test (2010).mp4" "Sintel Test" 523
video    "$P/Movies/Loose Movie (2015).mkv" "Loose Movie" 587
video    "$P/Shows/Test Show (2020)/Season 01/Test Show (2020) S01E01.mkv" "Pilot" 659
video    "$P/Shows/Test Show (2020)/Season 01/Test Show (2020) S01E02.mkv" "Second" 698
audio    "$P/Music/Test Artist/Test Album (2021)/01 - One.flac" "One" 1 330
audio    "$P/Music/Test Artist/Test Album (2021)/02 - Two.flac" "Two" 2 392
# Local artwork and NFO metadata, read by the server's local providers (T2 compares both).
image    "$P/Movies/Big Buck Test (2008)/poster.jpg"
image    "$P/Movies/Big Buck Test (2008)/fanart.jpg"
cat > "$P/Movies/Big Buck Test (2008)/Big Buck Test (2008).nfo" <<'NFO'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<movie>
  <title>Big Buck Test</title>
  <plot>A generated test clip with three chapters.</plot>
  <genre>Animation</genre>
  <tag>fixture</tag>
  <studio>Fixture Studio</studio>
</movie>
NFO
image    "$P/Shows/Test Show (2020)/poster.jpg"
cat > "$P/Shows/Test Show (2020)/tvshow.nfo" <<'NFO'
<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<tvshow>
  <title>Test Show</title>
  <plot>A generated test show.</plot>
  <genre>Documentary</genre>
</tvshow>
NFO
image    "$P/Music/Test Artist/Test Album (2021)/folder.jpg"

# pack VARIANT SRC_DIR DEST_BASENAME  -> creates DEST_BASENAME.<ext> holding SRC_DIR's children
pack() {
    local variant="$1" src="$2" dest="$3"
    mkdir -p "$(dirname "$dest")"
    case "$variant" in
        zip-store)      (cd "$src" && zip -q -0 -r "$dest.zip" .) ;;
        zip-deflate)    (cd "$src" && zip -q -9 -r "$dest.zip" .) ;;
        tar)            tar -C "$src" -cf "$dest.tar" . ;;
        tar-gz)         tar -C "$src" -czf "$dest.tar.gz" . ;;
        tgz)            tar -C "$src" -czf "$dest.tgz" . ;;
        tar-bz2)        tar -C "$src" -cjf "$dest.tar.bz2" . ;;
        tar-xz)         tar -C "$src" -cJf "$dest.tar.xz" . ;;
        tar-zst)        tar -C "$src" --zstd -cf "$dest.tar.zst" . ;;
        # several xz blocks, as xz -T / pixz / pxz write them (block seek points)
        tar-xz-mt)      tar -C "$src" -cf - . | xz -T2 --block-size=1MiB -c > "$dest.tar.xz" ;;
        7z-store)       (cd "$src" && 7z a -bso0 -bsp0 -mx=0 "$dest.7z" . >/dev/null) ;;
        7z-lzma)        (cd "$src" && 7z a -bso0 -bsp0 -mx=7 "$dest.7z" . >/dev/null) ;;
        # LZMA2 in blocks with dictionary resets, as multi-threaded 7-Zip writes it (chunk seek points)
        7z-lzma2-mt)    (cd "$src" && 7z a -bso0 -bsp0 -m0=lzma2:c=1m -mmt=2 "$dest.7z" . >/dev/null) ;;
        rar-store)      (cd "$src" && rar a -idq -r -m0 "$dest.rar" . ) ;;
        rar-compressed) (cd "$src" && rar a -idq -r -m5 "$dest.rar" . ) ;;
        rar-multivolume) (cd "$src" && rar a -idq -r -m0 -v300k "$dest.rar" . ) ;;
        # old volume naming (.rar .r00 .r01); needs the RAR4 format, which
        # newer rar releases can no longer write - skipped there
        rar-multivolume-old) (cd "$src" && rar a -idq -r -m0 -ma4 -vn -v300k "$dest.rar" . ) ;;
        zip-split)      (cd "$src" && zip -q -0 -r -s 300k "$dest.zip" .) ;;
        7z-split)       (cd "$src" && 7z a -bso0 -bsp0 -mx=0 -v300k "$dest.7z" . >/dev/null) ;;
        raw-split-zip)  (cd "$src" && zip -q -0 -r "$dest.zip" .) \
                        && split -b 300k -d -a 3 --numeric-suffixes=1 "$dest.zip" "$dest.zip." \
                        && rm "$dest.zip" ;;
        raw-split-tar-gz) tar -C "$src" -czf "$dest.tar.gz" . \
                        && split -b 300k -d -a 3 --numeric-suffixes=1 "$dest.tar.gz" "$dest.tar.gz." \
                        && rm "$dest.tar.gz" ;;
        *) echo "unknown variant $variant" >&2; return 1 ;;
    esac
}
tool_for() {
    case "$1" in
        raw-split-zip) echo zip ;; raw-split-*) echo split ;;
        zip-*) echo zip ;; tar-zst) echo zstd ;; tar*|tgz) echo tar ;;
        7z-*) echo 7z ;; rar-*) echo rar ;;
    esac
}

pack_library() { # pack_library VARIANT DEST_ROOT
    pack "$1" "$P/Movies/Big Buck Test (2008)" "$2/Movies/Big Buck Test (2008)" \
    && pack "$1" "$P/Movies/Sintel Test (2010)" "$2/Movies/Sintel Test (2010)" \
    && cp -p "$P/Movies/Loose Movie (2015).mkv" "$2/Movies/" \
    && pack "$1" "$P/Shows/Test Show (2020)" "$2/Shows/Test Show (2020)" \
    && pack "$1" "$P/Music/Test Artist/Test Album (2021)" "$2/Music/Test Artist/Test Album (2021)"
}

# The last six are split / multi-volume sets: several files, one archive.
VARIANTS="zip-store zip-deflate tar tar-gz tgz tar-bz2 tar-xz tar-xz-mt tar-zst 7z-store 7z-lzma 7z-lzma2-mt rar-store rar-compressed"
VARIANTS="$VARIANTS rar-multivolume rar-multivolume-old zip-split 7z-split raw-split-zip raw-split-tar-gz"
for variant in $VARIANTS; do
    tool="$(tool_for "$variant")"
    if ! have "$tool"; then
        warn "variant $variant skipped: '$tool' is not installed"
        continue
    fi
    echo "Packing variant $variant..."
    A="$OUT/archived/$variant"
    if ! pack_library "$variant" "$A" 2>"$OUT/.pack-error"; then
        warn "variant $variant skipped: '$tool' could not create it ($(head -c 200 "$OUT/.pack-error" | tr '\n' ' '))"
        rm -rf "$A"
    fi
    rm -f "$OUT/.pack-error"
done

# A plain media file cut into numbered pieces stands in for the file itself.
echo "Packing variant raw-split-file..."
A="$OUT/archived/raw-split-file/Movies"
mkdir -p "$A"
split -b 300k -d -a 3 --numeric-suffixes=1 "$P/Movies/Loose Movie (2015).mkv" "$A/Loose Movie (2015).mkv."

# Archives inside archives: every level must still look like plain folders.
# nest OUTER INNER -> archived/nested-OUTER--INNER/
nest() {
    local outer="$1" inner="$2" name="nested-$1--$2" stage="$OUT/.stage" v tool
    for v in "$outer" "$inner"; do
        tool="$(tool_for "$v")"
        if ! have "$tool"; then warn "variant $name skipped: '$tool' is not installed"; return 0; fi
    done
    echo "Packing variant $name..."
    local A="$OUT/archived/$name"
    rm -rf "$stage"; mkdir -p "$stage/show" "$stage/artist" "$stage/movie"
    # Shows: the season is an archive inside the show's archive
    pack "$inner" "$P/Shows/Test Show (2020)/Season 01" "$stage/show/Season 01"
    find "$P/Shows/Test Show (2020)" -maxdepth 1 -type f -exec cp -p {} "$stage/show/" \;
    pack "$outer" "$stage/show" "$A/Shows/Test Show (2020)"
    # Music: the album is an archive inside the artist's archive
    pack "$inner" "$P/Music/Test Artist/Test Album (2021)" "$stage/artist/Test Album (2021)"
    pack "$outer" "$stage/artist" "$A/Music/Test Artist"
    # Movies: a gzip-compressed file inside the movie's archive
    gzip -c "$P/Movies/Big Buck Test (2008)/Big Buck Test (2008).mkv" > "$stage/movie/Big Buck Test (2008).mkv.gz"
    find "$P/Movies/Big Buck Test (2008)" -maxdepth 1 -type f ! -name '*.mkv' -exec cp -p {} "$stage/movie/" \;
    pack "$outer" "$stage/movie" "$A/Movies/Big Buck Test (2008)"
    pack "$outer" "$P/Movies/Sintel Test (2010)" "$A/Movies/Sintel Test (2010)"
    cp -p "$P/Movies/Loose Movie (2015).mkv" "$A/Movies/"
    rm -rf "$stage"
}
nest zip-store      zip-store
nest zip-deflate    zip-deflate
nest zip-store      tar-gz
nest tar-gz         zip-store
nest tar            tar
nest 7z-lzma        7z-lzma
nest zip-store      rar-store
nest rar-compressed zip-deflate

# Three levels: artist.zip > album.tar > track.flac.gz
echo "Packing variant nested-depth3..."
A="$OUT/archived/nested-depth3"; stage="$OUT/.stage"
rm -rf "$stage"; mkdir -p "$stage/album" "$stage/artist"
for track in "$P/Music/Test Artist/Test Album (2021)"/*.flac; do
    gzip -c "$track" > "$stage/album/$(basename "$track").gz"
done
find "$P/Music/Test Artist/Test Album (2021)" -maxdepth 1 -type f ! -name '*.flac' -exec cp -p {} "$stage/album/" \;
pack tar "$stage/album" "$stage/artist/Test Album (2021)"
pack zip-store "$stage/artist" "$A/Music/Test Artist"
# and a show at the same depth, so the variant has video for the T3 sessions:
# show.zip > Season 01.tar > episode.mkv.gz
mkdir -p "$stage/season" "$stage/show"
for ep in "$P/Shows/Test Show (2020)/Season 01"/*.mkv; do
    gzip -c "$ep" > "$stage/season/$(basename "$ep").gz"
done
pack tar "$stage/season" "$stage/show/Season 01"
find "$P/Shows/Test Show (2020)" -maxdepth 1 -type f -exec cp -p {} "$stage/show/" \;
pack zip-store "$stage/show" "$A/Shows/Test Show (2020)"
rm -rf "$stage"

# Single-file compressors: the compressed file stands in for the file itself.
for pair in "gz:gzip -k -c" "bz2:bzip2 -k -c" "xz:xz -k -c" "zst:zstd -q -c"; do
    ext="${pair%%:*}"; cmd="${pair#*:}"; tool="${cmd%% *}"
    if ! have "$tool"; then warn "variant single-$ext skipped: '$tool' is not installed"; continue; fi
    echo "Packing variant single-$ext..."
    A="$OUT/archived/single-$ext/Movies"
    mkdir -p "$A"
    # shellcheck disable=SC2086
    $cmd "$P/Movies/Loose Movie (2015).mkv" > "$A/Loose Movie (2015).mkv.$ext"
done

echo "Building edge cases..."
E="$OUT/edge"
SAMPLE="$P/Movies/Loose Movie (2015).mkv"
mkdir -p "$E/work"
cp "$SAMPLE" "$E/work/Edge Movie (2001).mkv"

# 1. truncated (corrupt) archive
(cd "$E/work" && zip -q -0 "$E/Corrupt (2001).zip" "Edge Movie (2001).mkv")
SIZE=$(stat -c %s "$E/Corrupt (2001).zip")
truncate -s $((SIZE / 2)) "$E/Corrupt (2001).zip"
# 2. password-protected archive
(cd "$E/work" && zip -q -0 -P secret "$E/Encrypted (2001).zip" "Edge Movie (2001).mkv")
# 3. empty archive, 4. archive without media
python3 - "$E" <<'PY'
import sys, zipfile, tarfile, io, os
edge = sys.argv[1]
zipfile.ZipFile(os.path.join(edge, "Empty (2001).zip"), "w").close()
with zipfile.ZipFile(os.path.join(edge, "No Media (2001).zip"), "w") as z:
    z.writestr("readme.txt", "nothing to play here\n")
# 5. path traversal and absolute paths: entries must never escape, never be written anywhere
with zipfile.ZipFile(os.path.join(edge, "Traversal (2001).zip"), "w") as z:
    z.writestr("../../escaped.txt", "must not appear outside the archive\n")
    z.writestr("/tmp/absolute-escaped.txt", "must not appear at an absolute path\n")
    z.write(os.path.join(edge, "work", "Edge Movie (2001).mkv"), "Traversal (2001).mkv")
# 6. tar with a symlink pointing outside: must not be followed
with tarfile.open(os.path.join(edge, "Symlink (2001).tar"), "w") as t:
    link = tarfile.TarInfo("passwd.mkv"); link.type = tarfile.SYMTYPE; link.linkname = "/etc/passwd"
    t.addfile(link)
    t.add(os.path.join(edge, "work", "Edge Movie (2001).mkv"), "Symlink (2001).mkv")
# 7. decompression bomb: tiny on disk, 512 MiB when expanded
with zipfile.ZipFile(os.path.join(edge, "Bomb (2001).zip"), "w", zipfile.ZIP_DEFLATED) as z:
    with z.open("Bomb (2001).mkv", "w", force_zip64=True) as entry:
        block = bytes(1 << 20)
        for _ in range(512):
            entry.write(block)
# 8. nested archive (used for the "nested archives off" test)
inner = io.BytesIO()
with zipfile.ZipFile(inner, "w") as z:
    z.write(os.path.join(edge, "work", "Edge Movie (2001).mkv"), "Nested (2001).mkv")
with zipfile.ZipFile(os.path.join(edge, "Nested (2001).zip"), "w") as z:
    z.writestr("inner.zip", inner.getvalue())
# 8b. twelve levels deep: beyond the default depth limit, must not hang the scan
data = open(os.path.join(edge, "work", "Edge Movie (2001).mkv"), "rb").read()
name = "Deep (2001).mkv"
for level in range(12, 0, -1):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as z:
        z.writestr(name, data)
    data, name = buffer.getvalue(), f"level{level:02d}.zip"
with open(os.path.join(edge, "Deep (2001).zip"), "wb") as handle:
    handle.write(data)
# 9. non-ASCII names
with zipfile.ZipFile(os.path.join(edge, "Фильм ☃ (2019).zip"), "w") as z:
    z.write(os.path.join(edge, "work", "Edge Movie (2001).mkv"), "Фильм ☃ (2019).mkv")
# 9b. a name with quotes that looks like an ffprobe option (T7: it must stay one path)
with zipfile.ZipFile(os.path.join(edge, 'Quote (2001)" -o af-injected.txt -user_agent "x.zip'), "w") as z:
    z.write(os.path.join(edge, "work", "Edge Movie (2001).mkv"), "Quote (2001).mkv")
# 10. comic book archive: Jellyfin's own book support owns this, the plugin must leave it alone
with zipfile.ZipFile(os.path.join(edge, "Comic 001.cbz"), "w") as z:
    z.writestr("page001.txt", "placeholder page\n")
PY
# 13. incomplete split set: the middle piece is missing, so the whole set is skipped
(cd "$E" && mkdir -p work2 && cp "$SAMPLE" "work2/Incomplete (2001).mkv" \
    && (cd work2 && zip -q -0 "$E/Incomplete (2001).zip" "Incomplete (2001).mkv") \
    && split -b 300k -d -a 3 --numeric-suffixes=1 "Incomplete (2001).zip" "Incomplete (2001).zip." \
    && rm -rf work2 "Incomplete (2001).zip" "Incomplete (2001).zip.002")
# 14. recovery / checksum files next to media: ignored
printf 'PAR2\0PKT placeholder\n' > "$E/Plain Neighbour (2001).par2"
printf '; checksum list placeholder\n' > "$E/Plain Neighbour (2001).sfv"
# 11. name collision: a real folder and an archive that would become the same folder
mkdir -p "$E/Collision (2001)"
cp "$SAMPLE" "$E/Collision (2001)/Collision (2001).mkv"
(cd "$E/work" && cp "Edge Movie (2001).mkv" "Collision (2001).mkv" \
    && zip -q -0 "$E/Collision (2001).zip" "Collision (2001).mkv" && rm "Collision (2001).mkv")
# 12. ordinary file next to archives: must behave exactly as before
cp "$SAMPLE" "$E/Plain Neighbour (2001).mkv"
rm -rf "$E/work"

echo "Recording snapshots..."
for tree in plain archived edge; do
    python3 "$HERE/treeguard.py" snapshot "$OUT/$tree" "$OUT/snapshots/$tree.json"
done

echo
echo "Fixtures written to $OUT"
if [ -s "$OUT/SKIPPED.txt" ]; then
    echo "Skipped (install the tool and re-run):"
    sed 's/^/  - /' "$OUT/SKIPPED.txt"
fi
