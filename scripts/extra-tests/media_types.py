#!/usr/bin/env python3
"""Media-type coverage test for Archive Folders 0.1.0.0 (the published release zip).

For every library type and both variants, the archive library is compared with a plain-folder
control on the same server: the normalised API dump (the suite's own T2 comparison), and then the
things a client actually fetches: direct-play bytes, a transcode, photos' images, book downloads,
lyrics, external subtitles, theme media, extras and trailers.

usage: media_types.py <Basic|Full> <results.json>
env:   AF_PLUGIN_DIR (unpacked plugin), AF_DOWNLOAD_TWEAK=1 (turn the download tweak on)
"""
import io
import json
import os
import sys
import time
import urllib.error
import urllib.request

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/mt-acc")
os.environ.setdefault("FFMPEG", "/usr/bin/ffmpeg")
import checks  # noqa: E402
import dump  # noqa: E402
import lib  # noqa: E402

MT = "/tmp/mt"
PLUGIN_DIR = os.environ.get("AF_PLUGIN_DIR", "/tmp/plugin")
KINDS = (("Movies", "movies"), ("Shows", "tvshows"), ("Music", "music"), ("MusicVideos", "musicvideos"),
         ("HomeVideos", "homevideos"), ("Books", "books"), ("Mixed", None))
VARIANTS = ("zip-store", "tar-gz")
MODE = sys.argv[1]
OUT = sys.argv[2]
lib.set_mode(MODE)
RESULTS = {"mode": MODE, "libraries": {}}


def set_tweak(jf, on):
    """The download tweak (settings page, Tweaks; off by default)."""
    guid = "5beb5bdc-8eab-4c7b-af95-22a14a9763f4"
    cfg = jf.call("GET", f"/Plugins/{guid}/Configuration")
    cfg["DownloadTweak"] = on
    jf.call("POST", f"/Plugins/{guid}/Configuration", cfg)


def log(msg):
    print(time.strftime("%H:%M:%S"), msg, flush=True)


def get(jf, path, query=None):
    try:
        return 200, jf.call("GET", path, query=query)
    except urllib.error.HTTPError as e:
        return e.code, None


def raw(jf, path):
    req = urllib.request.Request(jf.base + path, headers={"Authorization": f'MediaBrowser Token="{jf.token}"'})
    try:
        with urllib.request.urlopen(req, timeout=120) as resp:
            return resp.status, resp.read()
    except urllib.error.HTTPError as e:
        return e.code, b""


def items(jf, library_id):
    return jf.call("GET", "/Items", query={
        "Recursive": "true", "ParentId": library_id, "Fields": dump.FIELDS, "userId": jf.user_id,
        "EnableImages": "true"})["Items"]


def image_info(jf, item_id):
    code, body = raw(jf, f"/Items/{item_id}/Images/Primary?maxWidth=200")
    if code != 200:
        return f"HTTP {code}"
    from PIL import Image
    try:
        img = Image.open(io.BytesIO(body))
        return f"{img.format} {img.size[0]}x{img.size[1]}"
    except Exception as e:  # noqa: BLE001
        return f"undecodable ({e})"


def transcode(jf, item):
    if item["MediaType"] == "Audio":
        url = f"/Audio/{item['Id']}/stream.mp3?audioCodec=mp3&static=false&mediaSourceId={item['Id']}"
    else:
        url = f"/Videos/{item['Id']}/stream.mkv?videoCodec=h264&audioCodec=aac&static=false&mediaSourceId={item['Id']}"
    code, body = raw(jf, url)
    return code, len(body)


def subtitle_texts(jf, item):
    out = {}
    for src in item.get("MediaSources") or []:
        for s in src.get("MediaStreams") or []:
            if s.get("Type") == "Subtitle":
                code, body = raw(jf, f"/Videos/{item['Id']}/{src['Id']}/Subtitles/{s['Index']}/0/Stream.vtt")
                text = body.decode("utf-8", "replace")
                cues = [l for l in text.splitlines() if l and "-->" not in l and not l.startswith("WEBVTT") and not l.isdigit()]
                out[f"{s.get('Language')}/{s.get('Codec')}/{'ext' if s.get('IsExternal') else 'emb'}"] = (code, cues)
    return out


def names(jf, path):
    code, body = get(jf, path, {"userId": jf.user_id})
    if body is None:
        return f"HTTP {code}"
    if isinstance(body, dict):
        body = body.get("Items", [])
    return sorted(x.get("Name") for x in body)


def probe(jf, key, item, original, basic):
    """Everything a client fetches for one item. Returns a comparable dict (and byte problems)."""
    r = {}
    t = item["Type"]
    if item.get("MediaType") in ("Video", "Audio") and not item.get("IsFolder"):
        if original:
            problems, _ = checks.t3_item(jf, item, original)
            r["direct play bytes"] = problems or "equal"
        code, size = transcode(jf, item)
        r["transcode"] = f"HTTP {code}, {'non-empty' if size > 1000 else f'{size} bytes'}"
    if item.get("MediaType") == "Audio" and not item.get("IsFolder"):
        code, body = get(jf, f"/Audio/{item['Id']}/Lyrics")
        r["lyrics"] = [l.get("Text") for l in body.get("Lyrics", [])] if body else f"HTTP {code}"
    if t in ("Photo", "Book"):
        code, body = raw(jf, f"/Items/{item['Id']}/Download")
        r["download"] = f"HTTP {code}" + ("" if code != 200 else (", bytes equal" if original and body == open(original, "rb").read() else ", bytes differ"))
    if (item.get("ImageTags") or {}).get("Primary") or t == "Photo":
        r["primary image"] = image_info(jf, item["Id"])
    if t in ("Movie", "Series", "MusicVideo", "Episode", "Video"):
        r["theme songs"] = names(jf, f"/Items/{item['Id']}/ThemeSongs")
        r["theme videos"] = names(jf, f"/Items/{item['Id']}/ThemeVideos")
        r["special features"] = names(jf, f"/Items/{item['Id']}/SpecialFeatures")
        r["local trailers"] = names(jf, f"/Items/{item['Id']}/LocalTrailers")
    if item.get("MediaType") == "Video" and not item.get("IsFolder"):
        r["subtitles"] = subtitle_texts(jf, item)
    return r


def compare_probes(plain, arch):
    diffs = []
    for field in sorted(set(plain) | set(arch)):
        a, b = plain.get(field), arch.get(field)
        if field == "direct play bytes":
            if b != "equal":
                diffs.append(f"{field}: {b}")
            continue
        if field == "download" and a != b:
            diffs.append(f"{field}: plain={a} archive={b}")
            continue
        if a != b:
            diffs.append(f"{field}: plain={a!r:.200} archive={b!r:.200}")
    return diffs


def add_libraries(jf):
    for kind, ct in KINDS:
        jf.add_library(f"{kind} plain", ct, [os.path.join(MT, "plain", kind)])
        for v in VARIANTS:
            jf.add_library(f"{kind} {v}", ct, [os.path.join(MT, "archived", v, kind)])


def full_on(server, names_, full=True):
    jf = server.jf
    last = lib.status(jf).get("LastSwitch")
    jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": names_, "Full": full, "InPlace": False})
    deadline = time.time() + 3600
    while time.time() < deadline:
        time.sleep(2)
        st = lib.status(jf)
        if not st.get("Switching") and st.get("LastSwitch") != last:
            break
    lib.wait_idle(server)
    return lib.status(jf).get("LastSwitch")


def main():
    s = lib.Server("media-types").fresh()
    s.start(PLUGIN_DIR)
    jf = s.jf
    if os.environ.get("AF_DOWNLOAD_TWEAK") == "1":
        set_tweak(jf, True)
    RESULTS["download tweak"] = os.environ.get("AF_DOWNLOAD_TWEAK") == "1"
    st = lib.status(jf)
    log(f"plugin status: {st.get('Mode')} - {st.get('Reason')}")
    RESULTS["plugin"] = {"Mode": st.get("Mode"), "Reason": st.get("Reason")}
    add_libraries(jf)
    t = time.time()
    jf.scan()
    lib.wait_idle(s)
    log(f"scan done in {time.time() - t:.0f} s")
    if MODE == "Full":
        outcome = full_on(s, [f"{k} {v}" for k, _ in KINDS for v in VARIANTS])
        log(f"Full mode: {outcome}")
        RESULTS["full mode switch"] = outcome
        RESULTS["views"] = lib.status(jf).get("Views")
    libs = lib.libraries(jf)
    basic = MODE == "Basic"
    for kind, _ in KINDS:
        p_lib = libs[f"{kind} plain"]
        p_items = dump._hier(items(jf, p_lib["ItemId"]))
        p_dump = dump.library_dump(jf, p_lib["ItemId"], checks.location(p_lib))
        p_probe = {}
        for key, it in p_items.items():
            p_probe[key] = probe(jf, key, it, it.get("Path") if not it.get("IsFolder") else None, False)
        for v in VARIANTS:
            name = f"{kind} {v}"
            a_lib = libs[name]
            a_dump = dump.library_dump(jf, a_lib["ItemId"])
            plain = dump.restrict(p_dump, dump.expected_top_names(os.path.join(MT, "archived", v, kind)))
            dump_diffs = dump.compare(plain, a_dump, basic_mode=basic)
            a_items = dump._hier(items(jf, a_lib["ItemId"]))
            probe_diffs = {}
            for key, it in a_items.items():
                if key not in p_items:
                    continue
                original = p_items[key].get("Path") if not it.get("IsFolder") else None
                d = compare_probes(p_probe[key], probe(jf, key, it, original, basic))
                if d:
                    probe_diffs[key] = d
            types = {}
            for it in a_items.values():
                types[it["Type"]] = types.get(it["Type"], 0) + 1
            ptypes = {}
            for it in p_items.values():
                ptypes[it["Type"]] = ptypes.get(it["Type"], 0) + 1
            RESULTS["libraries"][name] = {"item types (archive)": types, "item types (plain)": ptypes,
                                         "dump differences": dump_diffs, "client differences": probe_diffs}
            log(f"{name}: {len(a_items)} items, {len(dump_diffs)} dump diffs, {sum(len(x) for x in probe_diffs.values())} client diffs")
    RESULTS["log errors"] = log_errors(s)
    s.stop()
    with open(OUT, "w") as f:
        json.dump(RESULTS, f, indent=1, sort_keys=True)


def log_errors(s):
    import glob
    out = []
    for path in glob.glob(os.path.join(s.dir, "log", "log_*.log")):
        for line in open(path, errors="replace"):
            if "[ERR]" in line or "Archive Folders" in line and ("[WRN]" in line):
                out.append(line.strip()[:400])
    return out[:200]


if __name__ == "__main__":
    main()
