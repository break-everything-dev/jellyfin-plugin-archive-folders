#!/usr/bin/env python3
"""Fixtures for the media types the original suite never covered.

plain/<Kind>/...            the control tree (ordinary files and folders)
archived/<variant>/<Kind>/  the same content, each top-level folder packed into one archive;
                            top-level loose files copied (zip-store) or gzipped singly (tar-gz)
"""
import os
import shutil
import subprocess
import sys
import zipfile

ROOT = sys.argv[1] if len(sys.argv) > 1 else "/tmp/mt"
P = os.path.join(ROOT, "plain")
FF = ["ffmpeg", "-nostdin", "-y", "-v", "error"]
VARIANTS = ("zip-store", "tar-gz")


def run(args):
    subprocess.run(args, check=True)


def mkdir_for(path):
    os.makedirs(os.path.dirname(path), exist_ok=True)


def src_video(seconds=3, tone=440):
    return ["-f", "lavfi", "-i", f"testsrc2=size=160x90:rate=24:duration={seconds}",
            "-f", "lavfi", "-i", f"sine=frequency={tone}:duration={seconds}"]


def video(path, vcodec, acodec, title, tone=440, extra=()):
    mkdir_for(path)
    run(FF + src_video(tone=tone) + ["-map", "0:v", "-map", "1:a", "-c:v", vcodec, "-c:a", acodec,
                                     "-metadata", f"title={title}", *extra, path])


def image(path, text_color="red", size="320x240"):
    mkdir_for(path)
    run(FF + ["-f", "lavfi", "-i", f"color=c={text_color}:size={size}:duration=1", "-frames:v", "1", path])


def jpeg_with_exif(path, model, when, orientation):
    from PIL import Image
    mkdir_for(path)
    img = Image.new("RGB", (400, 300), (30, 120, 200))
    exif = Image.Exif()
    exif[0x010F] = "TestCam"          # Make
    exif[0x0110] = model              # Model
    exif[0x0112] = orientation        # Orientation
    exif[0x0132] = when               # DateTime
    ifd = exif.get_ifd(0x8769)
    ifd[0x9003] = when                # DateTimeOriginal
    img.save(path, "JPEG", exif=exif.tobytes())


def audio(path, codec, title, track, tone, album, artist="Format Artist", year="2022", cover=None, extra=(), fmt=None):
    mkdir_for(path)
    args = FF + ["-f", "lavfi", "-i", f"sine=frequency={tone}:duration=3"]
    if cover:
        args += ["-i", cover, "-map", "0:a", "-map", "1:v", "-c:v", "mjpeg", "-disposition:v", "attached_pic",
                 "-metadata:s:v", "title=Album cover", "-metadata:s:v", "comment=Cover (front)"]
    args += ["-c:a", codec, "-metadata", f"title={title}", "-metadata", f"artist={artist}",
             "-metadata", f"album_artist={artist}", "-metadata", f"album={album}", "-metadata", f"track={track}",
             "-metadata", f"date={year}", "-metadata", "genre=Test Genre", *extra]
    if fmt:
        args += ["-f", fmt]
    run(args + [path])


def write(path, text):
    mkdir_for(path)
    with open(path, "w", encoding="utf-8") as f:
        f.write(text)


def epub(path, title, author, cover_jpg):
    mkdir_for(path)
    opf = f"""<?xml version="1.0" encoding="UTF-8"?>
<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
    <dc:identifier id="id">urn:isbn:9780000000002</dc:identifier>
    <dc:title>{title}</dc:title>
    <dc:creator>{author}</dc:creator>
    <dc:language>en</dc:language>
    <dc:date>2020-05-01</dc:date>
    <dc:publisher>Test Press</dc:publisher>
    <dc:description>A generated test book.</dc:description>
    <dc:subject>Testing</dc:subject>
    <meta name="cover" content="cover-image"/>
    <meta property="dcterms:modified">2020-05-01T00:00:00Z</meta>
  </metadata>
  <manifest>
    <item id="cover-image" href="cover.jpg" media-type="image/jpeg" properties="cover-image"/>
    <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
  </manifest>
  <spine><itemref idref="ch1"/></spine>
</package>"""
    with zipfile.ZipFile(path, "w") as z:
        z.writestr(zipfile.ZipInfo("mimetype"), "application/epub+zip")
        z.writestr("META-INF/container.xml", """<?xml version="1.0"?>
<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
</container>""", compress_type=zipfile.ZIP_DEFLATED)
        z.writestr("OEBPS/content.opf", opf, compress_type=zipfile.ZIP_DEFLATED)
        z.writestr("OEBPS/ch1.xhtml", f"""<?xml version="1.0" encoding="UTF-8"?>
<html xmlns="http://www.w3.org/1999/xhtml"><head><title>{title}</title></head><body><h1>Chapter 1</h1><p>Hello.</p></body></html>""",
                   compress_type=zipfile.ZIP_DEFLATED)
        z.writestr("OEBPS/nav.xhtml", """<?xml version="1.0" encoding="UTF-8"?>
<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops"><head><title>Nav</title></head>
<body><nav epub:type="toc"><ol><li><a href="ch1.xhtml">Chapter 1</a></li></ol></nav></body></html>""", compress_type=zipfile.ZIP_DEFLATED)
        z.write(cover_jpg, "OEBPS/cover.jpg")


def pdf(path, title):
    from PIL import Image
    mkdir_for(path)
    Image.new("RGB", (595, 842), (255, 255, 255)).save(path, "PDF", title=title, author="Book Author")


def cbz(path, page):
    mkdir_for(path)
    with zipfile.ZipFile(path, "w") as z:
        z.write(page, "001.jpg")
        z.write(page, "002.jpg")


def m4b(path, title, author, cover):
    mkdir_for(path)
    meta = path + ".ffmeta"
    with open(meta, "w") as f:
        f.write(";FFMETADATA1\n")
        for n in range(3):
            f.write(f"[CHAPTER]\nTIMEBASE=1/1000\nSTART={n * 2000}\nEND={(n + 1) * 2000}\ntitle=Chapter {n + 1}\n")
    run(FF + ["-f", "lavfi", "-i", "sine=frequency=300:duration=6", "-i", meta, "-i", cover,
              "-map", "0:a", "-map", "2:v", "-map_metadata", "1", "-map_chapters", "1",
              "-c:a", "aac", "-c:v", "mjpeg", "-disposition:v", "attached_pic",
              "-metadata", f"title={title}", "-metadata", f"artist={author}", "-metadata", f"album={title}",
              "-metadata", "genre=Audiobook", "-metadata", "date=2019", "-f", "ipod", path])
    os.remove(meta)


LRC = "[ti:{t}]\n[ar:Format Artist]\n[00:00.00]First line of {t}\n[00:01.50]Second line\n[00:02.50]Last line\n"


def build_plain():
    if os.path.exists(P):
        shutil.rmtree(P)
    os.makedirs(P)
    cover = os.path.join(ROOT, "cover-src.jpg")
    image(cover, "orange", "300x300")

    # ---------------- Movies: other containers, external subs/audio, versions, parts, extras, attachments
    m = os.path.join(P, "Movies")
    video(f"{m}/AVI Film (2001)/AVI Film (2001).avi", "mpeg4", "libmp3lame", "AVI Film", 440)
    video(f"{m}/TS Film (2002)/TS Film (2002).ts", "libx264", "aac", "TS Film", 470, extra=["-f", "mpegts"])
    video(f"{m}/WebM Film (2003)/WebM Film (2003).webm", "libvpx-vp9", "libopus", "WebM Film", 500, extra=["-b:v", "100k"])
    write(f"{m}/WebM Film (2003)/WebM Film (2003).en.vtt", "WEBVTT\n\n00:00:00.000 --> 00:00:02.000\nHello VTT\n")
    write(f"{m}/WebM Film (2003)/WebM Film (2003).fr.ass",
          "[Script Info]\nScriptType: v4.00+\n\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n"
          "Style: Default,Arial,20,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1\n\n"
          "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:00.00,0:00:02.00,Default,,0,0,0,,Bonjour ASS\n")
    video(f"{m}/MOV Film (2004)/MOV Film (2004).mov", "libx264", "aac", "MOV Film", 530)
    run(FF + ["-f", "lavfi", "-i", "sine=frequency=900:duration=3", "-c:a", "libvorbis",
              f"{m}/MOV Film (2004)/MOV Film (2004).de.mka"])
    video(f"{m}/Versions Film (2005)/Versions Film (2005) - 1080p.mkv", "libx264", "aac", "Versions Film", 560)
    video(f"{m}/Versions Film (2005)/Versions Film (2005) - 720p.mkv", "libx264", "aac", "Versions Film", 570)
    video(f"{m}/Parts Film (2006)/Parts Film (2006) - part1.mkv", "libx264", "aac", "Parts Film", 590)
    video(f"{m}/Parts Film (2006)/Parts Film (2006) - part2.mkv", "libx264", "aac", "Parts Film", 610)
    video(f"{m}/Extras Film (2007)/Extras Film (2007).mp4", "libx264", "aac", "Extras Film", 630)
    video(f"{m}/Extras Film (2007)/Extras Film (2007)-trailer.mp4", "libx264", "aac", "Extras trailer", 650)
    video(f"{m}/Extras Film (2007)/trailers/Teaser.mp4", "libx264", "aac", "Teaser", 670)
    video(f"{m}/Extras Film (2007)/behind the scenes/Making Of.mkv", "libx264", "aac", "Making Of", 690)
    video(f"{m}/Extras Film (2007)/backdrops/Theme Clip.mp4", "libx264", "aac", "Theme Clip", 710)
    audio(f"{m}/Extras Film (2007)/theme.mp3", "libmp3lame", "Theme", 1, 730, "Extras Film OST")
    video(f"{m}/WMV Film (2008)/WMV Film (2008).wmv", "wmv2", "wmav2", "WMV Film", 750, extra=["-f", "asf"])
    video(f"{m}/OGV Film (2009)/OGV Film (2009).ogv", "libtheora", "libvorbis", "OGV Film", 770, extra=["-f", "ogg"])
    # Embedded subtitle streams and an attached cover image (the Embedded Image Extractor's source).
    sub = os.path.join(ROOT, "embedded.srt")
    write(sub, "1\n00:00:00,000 --> 00:00:02,000\nEmbedded\n")
    mkdir_for(f"{m}/Cover Film (2010)/x")
    run(FF + src_video(tone=790) + ["-i", sub, "-map", "0:v", "-map", "1:a", "-map", "2:0", "-c:v", "libx264", "-c:a", "aac",
                                    "-c:s", "srt", "-metadata:s:s:0", "language=eng",
                                    "-attach", cover, "-metadata:s:t", "mimetype=image/jpeg", "-metadata:s:t", "filename=cover.jpg",
                                    "-metadata", "title=Cover Film", f"{m}/Cover Film (2010)/Cover Film (2010).mkv"])

    # ---------------- Shows: specials, multi-episode file, episode thumb, season poster, extras, theme
    s = os.path.join(P, "Shows", "Extra Show (2019)")
    video(f"{s}/Season 01/Extra Show (2019) S01E01.mkv", "libx264", "aac", "Opener", 810)
    video(f"{s}/Season 01/Extra Show (2019) S01E02-E03.mkv", "libx264", "aac", "Double", 830)
    write(f"{s}/Season 01/Extra Show (2019) S01E01.en.srt", "1\n00:00:00,000 --> 00:00:02,000\nEpisode sub\n")
    image(f"{s}/Season 01/Extra Show (2019) S01E01-thumb.jpg", "green")
    video(f"{s}/Season 00/Extra Show (2019) S00E01.mkv", "libx264", "aac", "Special", 850)
    image(f"{s}/season01-poster.jpg", "purple")
    image(f"{s}/poster.jpg", "blue")
    video(f"{s}/extras/Show Making Of.mkv", "libx264", "aac", "Show Making Of", 870)
    audio(f"{s}/theme.mp3", "libmp3lame", "Show Theme", 1, 890, "Extra Show OST")

    # ---------------- Music: other formats, embedded covers, lyrics, multi-disc
    a = os.path.join(P, "Music", "Format Artist")
    alb = f"{a}/Format Album (2022)"
    audio(f"{alb}/01 - MP3 Track.mp3", "libmp3lame", "MP3 Track", 1, 330, "Format Album", cover=cover, extra=["-id3v2_version", "3"])
    write(f"{alb}/01 - MP3 Track.lrc", LRC.format(t="MP3 Track"))
    audio(f"{alb}/02 - M4A Track.m4a", "aac", "M4A Track", 2, 350, "Format Album", cover=cover)
    write(f"{alb}/02 - M4A Track.txt", "Plain lyric line one\nPlain lyric line two\n")
    audio(f"{alb}/03 - OGG Track.ogg", "libvorbis", "OGG Track", 3, 370, "Format Album", extra=["-metadata", "LYRICS=[00:00.00]Embedded ogg lyric"])
    audio(f"{alb}/04 - Opus Track.opus", "libopus", "Opus Track", 4, 390, "Format Album")
    audio(f"{alb}/05 - WAV Track.wav", "pcm_s16le", "WAV Track", 5, 410, "Format Album")
    audio(f"{alb}/06 - ALAC Track.m4a", "alac", "ALAC Track", 6, 430, "Format Album")
    disc = f"{a}/Disc Album (2023)"
    audio(f"{disc}/CD1/01 - Disc One Song.mp3", "libmp3lame", "Disc One Song", 1, 450, "Disc Album", year="2023", extra=["-metadata", "disc=1/2"])
    audio(f"{disc}/CD2/01 - Disc Two Song.mp3", "libmp3lame", "Disc Two Song", 1, 470, "Disc Album", year="2023", extra=["-metadata", "disc=2/2"])

    # ---------------- Music videos
    mv = os.path.join(P, "MusicVideos")
    video(f"{mv}/Video Artist/Song One.mp4", "libx264", "aac", "Song One", 490, extra=["-metadata", "artist=Video Artist"])
    write(f"{mv}/Video Artist/Song One.nfo", "<?xml version=\"1.0\"?>\n<musicvideo><title>Song One</title><artist>Video Artist</artist>"
          "<album>Clips</album><year>2018</year><plot>A test music video.</plot></musicvideo>\n")
    video(f"{mv}/Video Artist/Song Two.webm", "libvpx-vp9", "libopus", "Song Two", 510, extra=["-b:v", "100k"])
    image(f"{mv}/Video Artist/folder.jpg", "yellow")

    # ---------------- Home videos and photos
    h = os.path.join(P, "HomeVideos", "Holiday 2020")
    video(f"{h}/Clip One.mp4", "libx264", "aac", "Clip One", 530)
    jpeg_with_exif(f"{h}/IMG_0001.jpg", "Model A", "2020:07:01 10:20:30", 6)
    image(f"{h}/IMG_0002.png", "cyan")
    image(f"{h}/IMG_0003.webp", "magenta")
    run(FF + ["-f", "lavfi", "-i", "testsrc2=size=120x90:rate=5:duration=1", f"{h}/IMG_0004.gif"])
    image(f"{h}/IMG_0005.tiff", "white")
    image(f"{h}/IMG_0006.bmp", "gray")
    video(f"{h}/Day Two/Clip Two.mov", "libx264", "aac", "Clip Two", 550)
    jpeg_with_exif(f"{h}/Day Two/IMG_0007.jpg", "Model B", "2020:07:02 08:00:00", 1)
    jpeg_with_exif(os.path.join(P, "HomeVideos", "Loose Photo.jpg"), "Model C", "2021:01:01 12:00:00", 1)

    # ---------------- Books: epub, pdf, comic, audiobooks (single m4b with chapters, folder of mp3)
    b = os.path.join(P, "Books")
    epub(f"{b}/Book Author/Epub Book.epub", "Epub Book", "Book Author", cover)
    pdf(f"{b}/Book Author/PDF Book.pdf", "PDF Book")
    cbz(f"{b}/Comic Series/Comic 002.cbz", cover)
    m4b(f"{b}/Audio Author/Long Story.m4b", "Long Story", "Audio Author", cover)
    audio(f"{b}/Audio Author/Short Story/01 - Chapter One.mp3", "libmp3lame", "Chapter One", 1, 300, "Short Story", artist="Audio Author", year="2018")
    audio(f"{b}/Audio Author/Short Story/02 - Chapter Two.mp3", "libmp3lame", "Chapter Two", 2, 320, "Short Story", artist="Audio Author", year="2018")

    # ---------------- Mixed (no content type)
    x = os.path.join(P, "Mixed", "Mixed Folder")
    video(f"{x}/Mixed Movie (2011).mkv", "libx264", "aac", "Mixed Movie", 570)
    audio(f"{x}/Mixed Song.mp3", "libmp3lame", "Mixed Song", 1, 590, "Mixed Album", artist="Mixed Artist")
    jpeg_with_exif(f"{x}/Mixed Photo.jpg", "Model D", "2022:02:02 02:02:02", 1)
    epub(f"{x}/Mixed Book.epub", "Mixed Book", "Mixed Author", cover)

    for f in (cover, sub):
        os.remove(f)


def pack(variant, src, dest):
    mkdir_for(dest)
    if variant == "zip-store":
        run(["bash", "-c", f'cd "{src}" && zip -q -0 -r "{dest}.zip" .'])
    elif variant == "tar-gz":
        run(["tar", "-C", src, "-czf", dest + ".tar.gz", "."])


def build_archived():
    for variant in VARIANTS:
        out = os.path.join(ROOT, "archived", variant)
        if os.path.exists(out):
            shutil.rmtree(out)
        for kind in sorted(os.listdir(P)):
            for entry in sorted(os.listdir(os.path.join(P, kind))):
                src = os.path.join(P, kind, entry)
                dest = os.path.join(out, kind, entry)
                if os.path.isdir(src):
                    pack(variant, src, dest)
                elif variant == "tar-gz":
                    mkdir_for(dest)
                    run(["bash", "-c", f'gzip -c "{src}" > "{dest}.gz"'])
                else:
                    mkdir_for(dest)
                    shutil.copy2(src, dest)


if __name__ == "__main__":
    build_plain()
    build_archived()
    print("fixtures in", ROOT)
