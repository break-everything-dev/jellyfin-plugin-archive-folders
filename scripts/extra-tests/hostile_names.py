#!/usr/bin/env python3
"""Names that would change a program's command line, in archives and in their file names.

Basic mode's item paths end up in the server's ffmpeg and ffprobe command lines, inside double
quotes. A name with a double quote, a backslash or a control character must reach those programs
as part of the path, never as an option of its own. Every film is compared with a plain-folder
twin of the same name: the normalised dump, direct-play bytes, a transcode and the external
subtitle. The names that look like options would make ffprobe or ffmpeg write a file; none may
appear.

usage: hostile_names.py <Basic|Full> OUT.json
env:   AF_PLUGIN_DIR (unpacked plugin)
"""
import glob
import io
import json
import os
import shutil
import subprocess
import sys
import tarfile
import zipfile

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
MODE, OUT = sys.argv[1], sys.argv[2]
import media_types as mt  # noqa: E402  (reads the same two arguments)

BASE = "/tmp/hn"
MARK = "af-injected"
SRT = "1\n00:00:00,000 --> 00:00:02,000\nHello from the subtitle\n"
# Each film's name (its folder, or the archive's own name) and the name of the video inside.
FILMS = {
    'Say "Hi" (2001)': 'Say "Hi" (2001)',
    f'Option (2002)" -o {MARK}-1.txt -user_agent "x': "Option (2002)",
    f'Output (2003)" -y {MARK}-2.mkv -user_agent "x': "Output (2003)",
    "Inner (2004)": f'Inner (2004)" -o {MARK}-3.txt -user_agent "x',
    '"Quoted" (2005)': '"Quoted" (2005)',
    "Line\nBreak\tTab (2006)": "Line\nBreak\tTab (2006)",
    "100% Real #1 What? (2007)": "100% Real #1 What? (2007)",
    "It's %22 Literal (2008)": "It's %22 Literal (2008)",
    # Only the archive's own name can hold a backslash: inside an archive it separates folders.
    "Back\\slash (2009)": "Backslash (2009)",
}


def make():
    shutil.rmtree(BASE, ignore_errors=True)
    os.makedirs(BASE)
    sample = os.path.join(BASE, "sample.mkv")
    subprocess.run([os.environ["FFMPEG"], "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=6",
                    "-f", "lavfi", "-i", "sine=frequency=440:duration=6", "-c:v", "libx264", "-preset", "ultrafast",
                    "-c:a", "aac", "-metadata", "title=", sample], check=True)
    with open(sample, "rb") as f:
        media = f.read()
    os.remove(sample)
    for name, inner in FILMS.items():
        folder = os.path.join(BASE, "plain", "Movies", name)
        os.makedirs(folder)
        with open(os.path.join(folder, inner + ".mkv"), "wb") as f:
            f.write(media)
        with open(os.path.join(folder, inner + ".en.srt"), "w") as f:
            f.write(SRT)
        os.makedirs(os.path.join(BASE, "tar", "Movies"), exist_ok=True)
        with tarfile.open(os.path.join(BASE, "tar", "Movies", name + ".tar.gz"), "w:gz") as t:
            for ext, data in ((".mkv", media), (".en.srt", SRT.encode())):
                info = tarfile.TarInfo(inner + ext)
                info.size, info.mtime = len(data), 1_700_000_000
                t.addfile(info, io.BytesIO(data))
        os.makedirs(os.path.join(BASE, "zip", "Movies"), exist_ok=True)
        with zipfile.ZipFile(os.path.join(BASE, "zip", "Movies", name + ".zip"), "w", zipfile.ZIP_STORED) as z:
            z.writestr(inner + ".mkv", media)
            z.writestr(inner + ".en.srt", SRT)


def injected(server):
    """Files an injected option would have written: in the server's working folder or anywhere it writes."""
    cwd = os.readlink(f"/proc/{server.pid}/cwd") if server.pid and os.path.exists(f"/proc/{server.pid}/cwd") else os.getcwd()
    return sorted(glob.glob(os.path.join(cwd, f"{MARK}*")) + glob.glob(os.path.join(os.getcwd(), f"{MARK}*"))
                  + glob.glob(os.path.join(server.dir, "**", f"{MARK}*"), recursive=True))


def main():
    make()
    treeguard = os.path.join(mt.lib.ROOT, "scripts", "treeguard.py")
    subprocess.run([sys.executable, treeguard, "snapshot", BASE, BASE + ".snap.json"], check=True, stdout=subprocess.DEVNULL)
    result = {"mode": MODE, "libraries": {}}
    s = mt.lib.Server("hostile-names").fresh()
    s.start(mt.PLUGIN_DIR)
    jf = s.jf
    jf.add_library("Movies plain", "movies", [os.path.join(BASE, "plain", "Movies")])
    for v in ("tar", "zip"):
        jf.add_library(f"Movies {v}", "movies", [os.path.join(BASE, v, "Movies")])
    jf.scan()
    mt.lib.wait_idle(s)
    if MODE == "Full":
        result["switch"] = mt.full_on(s, ["Movies tar", "Movies zip"])
    libs = mt.lib.libraries(jf)
    plain_items = mt.dump._hier(mt.items(jf, libs["Movies plain"]["ItemId"]))
    plain = mt.dump.library_dump(jf, libs["Movies plain"]["ItemId"])
    probes = {k: mt.probe(jf, k, i, i["Path"], False) for k, i in plain_items.items() if not i.get("IsFolder")}
    bad = 0
    for v in ("tar", "zip"):
        library = libs[f"Movies {v}"]["ItemId"]
        diffs = mt.dump.compare(plain, mt.dump.library_dump(jf, library), basic_mode=MODE == "Basic")
        client = {}
        for key, item in mt.dump._hier(mt.items(jf, library)).items():
            if key in probes:
                d = mt.compare_probes(probes[key], mt.probe(jf, key, item, plain_items[key]["Path"], MODE == "Basic"))
                if d:
                    client[key] = d
        films = [i for i in mt.items(jf, library) if i["Type"] == "Movie"]
        silent = [i["Name"] for i in films if not i.get("RunTimeTicks") or len(i.get("MediaStreams") or []) < 3]
        result["libraries"][v] = {"films": len(films), "without duration, streams or subtitle": silent,
                                  "dump differences": diffs, "client differences": client}
        bad += len(diffs) + len(client) + len(silent) + (len(films) != len(FILMS))
    result["files written by injected options"] = injected(s)
    bad += len(result["files written by injected options"])
    s.stop()
    guard = subprocess.run([sys.executable, treeguard, "verify", BASE, BASE + ".snap.json"], capture_output=True, text=True)
    result["archives unchanged"] = guard.returncode == 0
    bad += guard.returncode != 0
    result["verdict"] = "PASS" if not bad else f"FAIL ({bad})"
    with open(OUT, "w") as f:
        json.dump(result, f, indent=1, ensure_ascii=False)
    print(json.dumps(result, indent=1, ensure_ascii=False))
    sys.exit(bool(bad))


if __name__ == "__main__":
    main()
