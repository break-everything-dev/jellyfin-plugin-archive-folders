"""T2 (indistinguishable) and T3 (playback) checks, used by several tests."""
import base64
import os
import re
import statistics
import time
import urllib.error
import urllib.parse
import urllib.request

import dump
import lib
from lib import FIX, KINDS, libraries, timing_class

CHUNK = 64 * 1024


def t2_variant(jf, variant, kinds=None, root=None):
    """Differences between '<Kind> <variant>' and '<Kind> plain' for each kind present. {kind: [diffs]}."""
    libs = libraries(jf)
    root = root or os.path.join(FIX, "archived", variant)
    out = {}
    for kind, _ in KINDS:
        name = f"{kind} {variant}"
        if (kinds and kind not in kinds) or not os.path.isdir(os.path.join(root, kind)):
            continue
        if name not in libs:
            out[kind] = [f"library {name} missing"]
            continue
        plain = dump.library_dump(jf, libs[f"{kind} plain"]["ItemId"], location(libs[f"{kind} plain"]))
        plain = dump.restrict(plain, dump.expected_top_names(lib.real(os.path.join(root, kind))))
        archived = dump.library_dump(jf, libs[name]["ItemId"])
        out[kind] = dump.compare(plain, archived, basic_mode=lib.MODE == "Basic")
    return out


def location(library):
    """The folder a library points at (a Full mode library may point at a separate view)."""
    return (library.get("Locations") or [None])[0]


def _items(jf, library_id, fields="Path,MediaSources,ParentId"):
    return jf.call("GET", "/Items", query={
        "Recursive": "true", "ParentId": library_id, "Fields": fields, "userId": jf.user_id,
    })["Items"]


def media_pairs(jf, variant, kind):
    """(archive item, plain file path) for every video/audio item of a variant library."""
    libs = libraries(jf)
    plain_items = None
    pairs = []
    mounted = views(jf)
    for key, item in dump._hier(_items(jf, libs[f"{kind} {variant}"]["ItemId"])).items():
        if item.get("MediaType") not in ("Video", "Audio") or item.get("IsFolder"):
            continue
        original = plain_path(variant, kind, real_path(item.get("Path", ""), mounted))
        if original is None or not os.path.isfile(original):
            # Fallback by position in the hierarchy; needs the plain library on the same server.
            if plain_items is None:
                plain_lib = libs.get(f"{kind} plain")
                plain_items = dump._hier(_items(jf, plain_lib["ItemId"])) if plain_lib else {}
            plain = plain_items.get(key)
            original = plain["Path"] if plain else None
        pairs.append((item, original))
    return pairs


def real_path(path, mounted):
    """A path below a Full mode view, as the same path below the view's real folder."""
    for v in mounted:
        mount, source = v.get("MountPoint", ""), v.get("Source", "")
        if mount and source and path.startswith(mount.rstrip("/") + "/"):
            return source.rstrip("/") + path[len(mount.rstrip("/")):]
    return path


def plain_path(variant, kind, path):
    """The plain/ file an item stands for, from its path: a real path below the variant, or a plugin
    URL http://127.0.0.1:port/token/base64url(first piece)/Display name/inner/path."""
    archived = os.path.join(FIX, "archived", variant, kind)
    if path.startswith(archived + "/"):
        return os.path.join(FIX, "plain", kind, os.path.relpath(path, archived))
    m = re.match(r"^http://127\.0\.0\.1:\d+/[^/]+/([^/]+)/(.+)$", path)
    if not m:
        return None
    piece = base64.urlsafe_b64decode(m.group(1) + "=" * (-len(m.group(1)) % 4)).decode()
    if not piece.startswith(archived + "/"):
        return None
    rel_dir = os.path.relpath(os.path.dirname(piece), archived)
    return os.path.normpath(os.path.join(FIX, "plain", kind, rel_dir, urllib.parse.unquote(m.group(2))))


def _range(jf, url, start, end):
    req = urllib.request.Request(jf.base + url, headers={
        "Authorization": f'MediaBrowser Token="{jf.token}"', "Range": f"bytes={start}-{end}"})
    t = time.monotonic()
    with urllib.request.urlopen(req, timeout=60) as resp:
        first = resp.read(1)
        ttfb = time.monotonic() - t
        body = first + resp.read()
        return resp.status, body, ttfb


def direct_url(item):
    kind = "Audio" if item["MediaType"] == "Audio" else "Videos"
    return f"/{kind}/{item['Id']}/stream?static=true&mediaSourceId={item['Id']}"


def t3_item(jf, item, original):
    """Range reads at start, middle and end, compared with the original. Returns (problems, timings)."""
    problems = []
    if not original:
        return [f"{item['Name']}: no plain counterpart"], {}
    # Read the original from the real files (below any Full mode view) when they are reachable.
    if os.path.exists(lib.real(original)):
        original = lib.real(original)
    size = os.path.getsize(original)
    url = direct_url(item)
    timings = {}
    with open(original, "rb") as f:
        for label, start in (("start", 0), ("middle", size // 2), ("end", max(0, size - CHUNK)), ("back", 0)):
            end = min(size, start + CHUNK) - 1
            try:
                code, body, ttfb = _range(jf, url, start, end)
            except urllib.error.HTTPError as e:
                problems.append(f"{item['Name']} {label}: HTTP {e.code}")
                continue
            f.seek(start)
            want = f.read(end - start + 1)
            if code != 206 or body != want:
                problems.append(f"{item['Name']} {label}: status {code}, {len(body)} bytes, equal={body == want}")
            timings[label] = round(ttfb, 3)
    return problems, timings


def _session(jf, item, params, seconds_limit=120):
    """Reads a progressive transcode/remux stream to the end, starting at the middle. Returns (ok, detail)."""
    runtime = item.get("RunTimeTicks") or 0
    query = "&".join(f"{k}={v}" for k, v in dict(params, mediaSourceId=item["Id"], startTimeTicks=runtime // 2).items())
    kind = "Audio" if item["MediaType"] == "Audio" else "Videos"
    req = urllib.request.Request(f"{jf.base}/{kind}/{item['Id']}/stream.{params['container']}?{query}",
                                 headers={"Authorization": f'MediaBrowser Token="{jf.token}"'})
    t = time.monotonic()
    total = 0
    try:
        with urllib.request.urlopen(req, timeout=seconds_limit) as resp:
            while True:
                block = resp.read(256 * 1024)
                if not block:
                    break
                total += len(block)
    except (urllib.error.URLError, TimeoutError, ConnectionError) as e:
        return False, f"{e}"
    return total > 10_000, f"{total} bytes in {time.monotonic() - t:.1f} s"


def views(jf):
    """The plugin's Full mode views (empty in Basic mode)."""
    if lib.MODE == "Basic":
        return []
    try:
        return lib.status(jf).get("Views") or []
    except urllib.error.HTTPError as e:
        if e.code == 404:  # the plugin is not installed (or is disabled): no views
            return []
        raise


def t3_variant(jf, variant):
    """Direct-play byte checks for every media item, plus one transcode and one remux session.
    Returns (problems, timing summary)."""
    problems, timings = [], []
    first_video = None
    for kind, _ in KINDS:
        if not os.path.isdir(os.path.join(FIX, "archived", variant, kind)):
            continue
        for item, original in media_pairs(jf, variant, kind):
            p, t = t3_item(jf, item, original)
            problems += [f"{kind}: {x}" for x in p]
            if t:
                timings.append(t)
            if first_video is None and item["MediaType"] == "Video" and "Path" in item and lib.archive_item(item["Path"], views(jf)):
                first_video = item
    if first_video is None:
        problems.append("no archive-backed video to transcode")
    else:
        ok, detail = _session(jf, first_video, {"container": "mkv", "videoCodec": "h264", "audioCodec": "aac", "static": "false"})
        if not ok:
            problems.append(f"transcode with seek failed: {detail}")
        ok, detail = _session(jf, first_video, {"container": "mkv", "videoCodec": "copy", "audioCodec": "copy", "static": "false"})
        if not ok:
            problems.append(f"remux with seek failed: {detail}")

    def stat(label):
        values = [t[label] for t in timings if label in t]
        return {"max": max(values), "median": round(statistics.median(values), 3)} if values else None

    summary = {"class": timing_class(variant), "items": len(timings), "start": stat("start"),
               "seek": stat("middle"), "end": stat("end"), "seek_back": stat("back")}
    return problems, summary


def timing_ok(summary):
    """Spec T3 targets: stored start/seek <= 1 s; compressed start <= 3 s and seek back <= 2 s."""
    if not summary.get("start"):
        return False, "no timings"
    if summary["class"] in ("stored", "nested-stored"):
        worst = max(summary["start"]["max"], summary["seek"]["max"], summary["end"]["max"], summary["seek_back"]["max"])
        return worst <= 1.0, f"worst start/seek {worst:.2f} s (target 1 s)"
    ok = summary["start"]["max"] <= 3.0 and summary["seek_back"]["max"] <= 2.0
    return ok, (f"start max {summary['start']['max']:.2f} s (target 3 s), seek back max "
                f"{summary['seek_back']['max']:.2f} s (target 2 s), forward seek max {summary['seek']['max']:.2f} s")
