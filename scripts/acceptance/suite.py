"""Acceptance suite (spec section 3, T1-T20), once per mode (T16).

Basic mode runs here. Full mode needs FUSE in the sandbox; without it every Full-mode test is
reported "not run" with what it needs (T16), and the Full-mode filesystem layer is covered by unit
tests that drive the filesystem operations without a mount.

usage: python3 scripts/acceptance/suite.py [TEST ...]     (default: all)
env:   JF_FIXTURES (/tmp/jf-fixtures), ACC_WORK (/var/tmp/acc), ACC_OUT (artifacts/acceptance),
       T15_DIR (SharpCompress test archives), ACC_CONFIGS ("read-only writable")
"""
import base64
import glob
import json
import os
import re
import shutil
import signal
import socket
import stat
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import checks  # noqa: E402
import dump  # noqa: E402
from lib import (FIX, KINDS, PLUGIN_GUID, ROOT, WORK, Repo, Results, Server, add_variant_libraries, stop_servers, du_mb,  # noqa: E402
                 find_media_copies, install, libraries, log, package, plugin, plugin_config, set_plugin_config,
                 status, uninstall, variants, wait_idle)

OUT = os.environ.get("ACC_OUT", os.path.join(ROOT, "artifacts", "acceptance"))
T15_DIR = os.environ.get("T15_DIR", "/tmp/t15/sharpcompress/tests/TestArchives/Archives")
VERSION = "0.1.0.0"
UPGRADE = "0.1.1.0"
MARKER = re.compile(r"^http://127\.0\.0\.1:\d+/[0-9a-f]{32}/")
# Errors the stock server logs in this sandbox with or without the plugin (no internet access).
SANDBOX_ERRORS = [r"plugin manifest: \"https://repo\.jellyfin\.org"]

RES = Results(OUT)
REPO = Repo()


def fuse_state():
    dev = os.path.exists("/dev/fuse")
    helper = shutil.which("fusermount3") or shutil.which("fusermount")
    return dev and helper is not None, f"/dev/fuse {'present' if dev else 'missing'}, fusermount3 {'found' if helper else 'not found'}"


def full_mode_not_run():
    usable, why = fuse_state()
    if usable:
        return False
    need = (f"needs FUSE in the sandbox ({why}): run the container with --device /dev/fuse --cap-add SYS_ADMIN "
            "(or equivalent) and install fuse3, then re-run this suite")
    for t in [f"T{i}" for i in range(1, 21)]:
        RES.add("Full", t, "NOT RUN", need)
    return True


# ---------------------------------------------------------------- T1
def t1():
    os.makedirs(OUT, exist_ok=True)
    build = subprocess.run(["dotnet", "build", "Jellyfin.Plugin.ArchiveFolders.slnx", "-c", "Release", "-m:1", "--nologo"],
                           cwd=os.path.join(ROOT, "src"), capture_output=True, text=True)
    open(os.path.join(OUT, "build.log"), "w").write(build.stdout + build.stderr)
    warnings = re.findall(r"(\d+) Warning\(s\)", build.stdout)
    unit = []
    for proj in sorted(p for p in os.listdir(os.path.join(ROOT, "src")) if p.endswith(".Tests")):
        r = subprocess.run(["dotnet", "test", proj, "-c", "Release", "--no-build", "-m:1"], cwd=os.path.join(ROOT, "src"),
                           capture_output=True, text=True)
        open(os.path.join(OUT, f"unit-{proj}.log"), "w").write(r.stdout + r.stderr)
        line = next((l.strip() for l in r.stdout.splitlines()[::-1] if "Passed!" in l or "Failed!" in l), "no result")
        unit.append((proj, r.returncode, re.sub(r", Duration.*", "", line)))
    try:
        zip_path = package(VERSION)
        manifest = json.load(open(os.path.join(ROOT, "dist", "manifest.json")))
    except (RuntimeError, OSError) as e:
        RES.add("Basic", "T1", "FAIL", f"packaging failed: {e}")
        return None
    REPO.start()
    main = Server("main").fresh()
    main.start()
    entry = install(main, VERSION)
    st = status(main.jf) if entry else None
    ok = (build.returncode == 0 and warnings and warnings[-1] == "0" and all(rc == 0 for _, rc, _ in unit)
          and entry is not None and entry.get("Status") == "Active" and st and st.get("Mode") == "Basic")
    detail = (f"build exit {build.returncode}, warnings {warnings[-1] if warnings else '?'}; unit tests: "
              + "; ".join(f"{p}: {l}" for p, _, l in unit)
              + f"; package {os.path.basename(zip_path)}, manifest versions {[v['version'] for v in manifest[0]['versions']]}; "
              + f"installed through the manifest: {entry and entry.get('Status')}, mode {st and st.get('Mode')}")
    RES.add("Basic", "T1", "PASS" if ok else "FAIL", detail)
    return main


# ---------------------------------------------------------------- T16 (Basic part)
def t16(main):
    st = status(main.jf)
    notice = "No usable FUSE" in main.logtext()
    page = main.jf.call("GET", "/web/ConfigurationPage", query={"name": "Archive Folders"}, raw=True)[2].decode(errors="replace")
    warns_first = "re-created" in page and "confirm(" in page
    set_plugin_config(main.jf, ForceBasicMode=True)
    main.restart()
    forced = status(main.jf)
    set_plugin_config(main.jf, ForceBasicMode=False)
    main.restart()
    back = status(main.jf)
    ok = (st["Mode"] == "Basic" and "FUSE" in (st.get("Reason") or "") and notice and warns_first
          and forced["Mode"] == "Basic" and "forced" in (forced.get("Reason") or "").lower() and back["Mode"] == "Basic")
    RES.add("Basic", "T16", "PASS" if ok else "FAIL",
            f"starts in {st['Mode']} with reason '{st.get('Reason')}', log notice {notice}; forced: {forced['Mode']} "
            f"('{forced.get('Reason')}'); unforced again: {back['Mode']}; settings page warns before a mode change: {warns_first}")


# ---------------------------------------------------------------- T2 / T3
def setup_main_libraries(main):
    for v in ["plain"] + variants():
        add_variant_libraries(main.jf, v)
    t = time.time()
    main.jf.scan()
    wait_idle(main)
    log(f"main scan {time.time() - t:.0f} s")


def t2(main, mode_label="Basic", only=None, label="T2"):
    bad = {}
    for v in only or variants():
        for kind, diffs in checks.t2_variant(main.jf, v).items():
            if diffs:
                bad[f"{kind} {v}"] = diffs[:5]
    count = len(only or variants())
    RES.add(mode_label, label, "FAIL" if bad else "PASS",
            f"{count} variants x Movies/Shows/Music compared with plain/: " + ("all equal (Basic-mode allowances only)" if not bad
                                                                             else f"{len(bad)} libraries differ: " + "; ".join(f"{k}: {v[0]}" for k, v in list(bad.items())[:6])),
            bad)
    return not bad


def t3(main, only=None, label="T3"):
    problems, timings, misses = {}, {}, []
    for v in only or variants():
        p, summary = checks.t3_variant(main.jf, v)
        timings[v] = summary
        if p:
            problems[v] = p[:5]
        ok, text = checks.timing_ok(summary)
        if not ok:
            misses.append(f"{v} ({summary['class']}): {text}")
    json.dump(timings, open(os.path.join(OUT, f"{label}_timings.json"), "w"), indent=1)
    verdict = "PASS" if not problems and not misses else "FAIL"
    detail = (f"{len(timings)} variants: bytes at start/middle/end equal the originals and one transcode + one remux with "
              f"seek completed: {'yes' if not problems else 'NO: ' + '; '.join(f'{k}: {v[0]}' for k, v in list(problems.items())[:5])}; "
              f"timing targets: {'all met' if not misses else 'MISSED: ' + '; '.join(misses[:8])}")
    RES.add("Basic", label, verdict, detail, {"problems": problems, "timings": timings})
    return verdict == "PASS"


# ---------------------------------------------------------------- T7
def t7(main):
    jf = main.jf
    mark = main.log_mark()
    before = du_mb(os.path.join(main.dir, "data")) + du_mb(os.path.join(main.dir, "cache"))
    # The comic needs a books library of its own: when one folder is in a movies and a books
    # library, the server resolves the shared folder once, and even without the plugin no Book
    # appears (checked on Jellyfin 12.4 without the plugin, 2026-12-07). So: books first, alone.
    jf.add_library("Edge books", "books", [os.path.join(FIX, "edge")])
    jf.scan()
    wait_idle(main)
    libs = libraries(jf)
    books = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs["Edge books"]["ItemId"], "Fields": "Path", "userId": jf.user_id})["Items"]
    jf.call("DELETE", "/Library/VirtualFolders", query={"name": "Edge books", "refreshLibrary": "false"})
    jf.scan()
    wait_idle(main)
    jf.add_library("Edge", "movies", [os.path.join(FIX, "edge")])
    jf.scan()
    wait_idle(main)
    after = du_mb(os.path.join(main.dir, "data")) + du_mb(os.path.join(main.dir, "cache"))
    text = main.logtext(mark)
    libs = libraries(jf)
    movies = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs["Edge"]["ItemId"], "Fields": "Path", "userId": jf.user_id})["Items"]
    names = {i["Name"]: i for i in movies}
    checks_ = {}
    for name in ("Bomb", "Corrupt", "Deep", "Encrypted", "Traversal", "Symlink"):
        checks_[f"warning for {name}"] = bool(re.search(rf"WRN\].*{name} \(2001\)", text))
    checks_["incomplete set skipped whole, warning names the missing piece"] = (
        "Incomplete" not in names and bool(re.search(r"WRN\].*Incomplete \(2001\)\.zip\.002", text)))
    checks_["par2/sfv ignored"] = not any(i.get("Path", "").endswith((".par2", ".sfv")) for i in movies)
    checks_["plain neighbour unchanged"] = any(i.get("Path", "").endswith("Plain Neighbour (2001).mkv") for i in movies)
    collision = [i for i in movies if i["Name"].startswith("Collision")]
    checks_["collision: real folder wins, archive warned"] = (
        len(collision) == 1 and not MARKER.match(collision[0].get("Path", "")) and bool(re.search(r"WRN\].*Collision \(2001\)\.zip", text)))
    checks_["comic archive is still a Book"] = any(i["Type"] == "Book" and i.get("Path", "").endswith("Comic 001.cbz") for i in books)
    checks_["unicode name"] = any("Фильм" in i["Name"] for i in movies)
    checks_["deep archive: nothing past the depth limit"] = not any("Deep" in i["Name"] and i.get("Path", "").count(".zip") > 9 for i in movies)
    checks_["bomb/deep wrote nothing to disk (data+cache growth < 5 MB)"] = after - before < 5
    checks_["scan completed without errors"] = not [l for l in text.splitlines() if "[ERR]" in l and not any(re.search(p, l) for p in SANDBOX_ERRORS)]
    failed = [k for k, v in checks_.items() if not v]
    RES.add("Basic", "T7", "FAIL" if failed else "PASS",
            ("all edge checks hold" if not failed else "failed: " + "; ".join(failed)) + f"; disk growth {after - before:.1f} MB",
            checks_)


# ---------------------------------------------------------------- T14
def nested_off_control():
    """plain/ with the contents of the inner archives taken out: what the nested variants hold directly."""
    root = os.path.join(WORK, "nested-off-control")
    wipe(root)
    copytree_w(os.path.join(FIX, "plain"), root)
    # The fixtures are read-only; the control is a scratch copy that must be trimmed.
    subprocess.run(["chmod", "-R", "u+w", root], check=True)
    os.remove(os.path.join(root, "Movies", "Big Buck Test (2008)", "Big Buck Test (2008).mkv"))
    shutil.rmtree(os.path.join(root, "Shows", "Test Show (2020)", "Season 01"))
    shutil.rmtree(os.path.join(root, "Music", "Test Artist", "Test Album (2021)"))
    return root


def t14(main):
    jf = main.jf
    nested = [v for v in variants() if v.startswith("nested-")]
    control = nested_off_control()
    set_plugin_config(jf, NestedArchives=False)
    add_variant_libraries(jf, "nested-off-control", root=control)
    jf.scan()
    wait_idle(main)
    libs = libraries(jf)
    bad = {}
    for v in nested:
        for kind, _ in KINDS:
            if not os.path.isdir(os.path.join(FIX, "archived", v, kind)):
                continue
            ctrl = dump.library_dump(jf, libs[f"{kind} nested-off-control"]["ItemId"], os.path.join(control, kind))
            ctrl = dump.restrict(ctrl, dump.expected_top_names(os.path.join(FIX, "archived", v, kind)))
            diffs = dump.compare(ctrl, dump.library_dump(jf, libs[f"{kind} {v}"]["ItemId"]), basic_mode=True)
            if diffs:
                bad[f"{kind} {v}"] = diffs[:4]
    playback = {}
    for v in nested:
        for kind, _ in KINDS:
            if os.path.isdir(os.path.join(FIX, "archived", v, kind)):
                for item, original in checks.media_pairs(jf, v, kind):
                    p, _ = checks.t3_item(jf, item, original)
                    if p:
                        playback[v] = p[:3]
    set_plugin_config(jf, NestedArchives=True)
    jf.scan()
    wait_idle(main)
    restored = t2(main, only=nested, label="T14-restore")
    RES.rows = [r for r in RES.rows if r["test"] != "T14-restore"]
    ok = not bad and not playback and restored
    RES.add("Basic", "T14", "PASS" if ok else "FAIL",
            f"nested off: {len(nested)} nested variants equal the control without inner archives: {not bad}"
            + (f" ({'; '.join(f'{k}: {v[0]}' for k, v in list(bad.items())[:4])})" if bad else "")
            + f"; direct contents play: {not playback}; on again + scan restores full T2: {restored}", {"diffs": bad, "playback": playback})


# ---------------------------------------------------------------- T17
FEATURE_FIELDS = {
    "Music artist and album folders": None, "Episode numbers": None, "Audio tags": None,
    "External subtitles and audio": None, "Embedded images and screen grabs": None,
    "Local artwork": None, "NFO metadata": None, "Trickplay": None,
}


OTHERS = ["tar", "7z-store"]


def t17(main):
    jf = main.jf
    sample = "zip-store"
    lines = []
    ok_all = True
    for feature in FEATURE_FIELDS:
        jf = main.jf  # a restart replaces the client (new token)
        set_plugin_config(jf, TestFailFeatures=[feature])
        mark = main.log_mark()
        for v in ["plain", sample, *OTHERS]:
            for kind, _ in KINDS:
                lib = libraries(jf).get(f"{kind} {v}")
                if lib:
                    jf.call("POST", f"/Items/{lib['ItemId']}/Refresh", query={
                        "Recursive": "true", "MetadataRefreshMode": "FullRefresh", "ImageRefreshMode": "FullRefresh",
                        "ReplaceAllMetadata": "true", "ReplaceAllImages": "true", "RegenerateTrickplay": "true"})
        jf.scan()
        wait_idle(main)
        st = status(jf)
        state = next((f for f in st.get("Features", []) if f["Name"] == feature), {})
        warned = feature in main.logtext(mark) and "needs updating" in main.logtext(mark)
        problems, _ = checks.t3_variant(jf, sample)
        # The failing feature's own effect is what the sample shows against plain/; every other
        # variant must differ from plain/ in exactly that way and no other (the failure did not spread).
        def spread_now():
            own = {k: sorted(d) for k, d in checks.t2_variant(jf, sample).items()}
            found = {}
            for v in OTHERS:
                for k, d in checks.t2_variant(jf, v).items():
                    extra = sorted(set(d) ^ set(own.get(k, [])))
                    if extra:
                        found[f"{k} {v}"] = extra[:3]
            return own, found

        own, spread = spread_now()
        if spread:
            # Image extraction for real files can still be in flight; the settled state decides.
            time.sleep(60)
            wait_idle(main)
            own, spread = spread_now()
        ok = state.get("State", "").lower().startswith("off") and warned and not problems and not spread
        ok_all &= ok
        lines.append(f"{feature}: off={state.get('State')}, warned={warned}, playback ok={not problems}, "
                     f"own effect {sum(len(d) for d in own.values())} differences, beyond it in {OTHERS}: {spread or 'none'}")
        set_plugin_config(jf, TestFailFeatures=[])
        main.restart()
    # Leave everything as it was: a full refresh with all features on.
    jf = main.jf
    for v in ["plain", sample, *OTHERS]:
        for kind, _ in KINDS:
            lib = libraries(jf).get(f"{kind} {v}")
            if lib:
                jf.call("POST", f"/Items/{lib['ItemId']}/Refresh", query={
                    "Recursive": "true", "MetadataRefreshMode": "FullRefresh", "ImageRefreshMode": "FullRefresh",
                    "ReplaceAllMetadata": "true", "ReplaceAllImages": "true", "RegenerateTrickplay": "true"})
    jf.scan()
    wait_idle(main)
    restored = t2(main, only=[sample, *OTHERS], label="T17-restore")
    RES.rows = [r for r in RES.rows if r["test"] != "T17-restore"]
    RES.add("Basic", "T17", "PASS" if ok_all and restored else "FAIL", "; ".join(lines) + f"; all on again restores T2: {restored}")


# ---------------------------------------------------------------- loopback listener (owner conditions, SPEC_QUESTIONS 3)
def _http_status(url, method="GET", headers=None, timeout=10):
    # Item paths hold display names as they are (spaces...); ffmpeg copes, urllib needs them quoted.
    url = urllib.parse.quote(url, safe=":/%?=&")
    req = urllib.request.Request(url, method=method, headers=headers or {})
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            r.read(64)
            return r.status
    except urllib.error.HTTPError as e:
        return e.code
    except (urllib.error.URLError, ConnectionError, OSError) as e:
        return f"refused ({getattr(e, 'reason', e)})"


def _tcp_open(host, port):
    try:
        with socket.create_connection((host, port), timeout=3):
            return True
    except OSError:
        return False


def _non_loopback_addresses():
    out = subprocess.run(["hostname", "-I"], capture_output=True, text=True).stdout.split()
    return [a for a in out if not a.startswith("127.") and a != "::1"]


def listener(main):
    """Owner conditions for the loopback listener: 127.0.0.1 only, token required, GET/HEAD with
    ranges for entries of archives inside library folders only, token never logged by the plugin,
    a taken port is an error (no silent move). Stop on disable/uninstall is checked in lifecycle."""
    jf = main.jf
    cfg = plugin_config(jf)
    token, port = cfg["Token"], cfg["LoopbackPort"]
    lib = libraries(jf)["Movies zip-store"]
    item = next(i for i in jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie",
                                                          "Fields": "Path", "userId": jf.user_id})["Items"] if "Sintel" in i["Name"])
    url = item["Path"]
    checks_ = {}
    checks_["valid token, GET with a range -> 206"] = _http_status(url, headers={"Range": "bytes=0-15"}) == 206
    checks_["valid token, HEAD -> 200"] = _http_status(url, "HEAD") == 200
    rest = url.split(f"/{token}/", 1)[1]
    checks_["missing token -> refused (404)"] = _http_status(f"http://127.0.0.1:{port}/{rest}") == 404
    wrong = "%032x" % int.from_bytes(os.urandom(16), "big")
    checks_["wrong token -> refused (404)"] = _http_status(f"http://127.0.0.1:{port}/{wrong}/{rest}") == 404
    checks_["token of the wrong length -> refused (404)"] = _http_status(f"http://127.0.0.1:{port}/{token[:-1]}/{rest}") == 404
    checks_["POST -> 405"] = _http_status(url, "POST") == 405
    checks_["PUT -> 405"] = _http_status(url, "PUT") == 405
    # An archive outside every library folder, addressed with the right token.
    outside = os.path.join(WORK, "listener-outside")
    wipe(outside)
    os.makedirs(outside)
    src = os.path.join(FIX, "archived", "zip-store", "Movies", "Sintel Test (2010).zip")
    copy = os.path.join(outside, "Sintel Test (2010).zip")
    shutil.copyfile(src, copy)
    key = base64.urlsafe_b64encode(copy.encode()).decode().rstrip("=")
    inner = rest.split("/", 1)[1]
    checks_["archive outside the library folders -> 404"] = _http_status(f"http://127.0.0.1:{port}/{token}/{key}/{inner}") == 404
    wipe(outside)
    addrs = _non_loopback_addresses()
    checks_[f"not reachable on non-loopback addresses {addrs}"] = bool(addrs) and not any(_tcp_open(a, port) for a in addrs)
    checks_["not reachable on ::1"] = not _tcp_open("::1", port)
    # The plugin's own log lines never contain the token; the server's own lines are counted only.
    text = main.logtext(0)
    plugin_lines = [l for l in text.splitlines() if "Jellyfin.Plugin.ArchiveFolders" in l and token in l]
    server_lines = [l for l in text.splitlines() if "Jellyfin.Plugin.ArchiveFolders" not in l and token in l]
    checks_["plugin log lines with the token: 0"] = not plugin_lines
    # Port taken at start-up: error in the log and on the settings page, no silent move.
    main.stop()
    blocker = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    blocker.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    blocker.bind(("127.0.0.1", port))
    blocker.listen(1)
    try:
        mark = main.log_mark()
        main.start()
        st = status(main.jf)
        logged = f"loopback port {port}" in main.logtext(mark) and "[ERR]" in main.logtext(mark)
        checks_["port taken: error on the settings page"] = str(port) in st.get("ListenerError", "")
        checks_["port taken: error in the log"] = logged
        checks_["port taken: port not switched"] = plugin_config(main.jf)["LoopbackPort"] == port
    finally:
        blocker.close()
        main.restart()
    st = status(main.jf)
    checks_["port free again: listener runs, no error"] = not st.get("ListenerError") and st.get("ListenerPort") == port \
        and _http_status(url, headers={"Range": "bytes=0-15"}) == 206
    ok = all(checks_.values())
    RES.add("Basic", "R5.7-listener", "PASS" if ok else "FAIL",
            "; ".join(f"{k}: {'ok' if v else 'FAILED'}" for k, v in checks_.items())
            + f" | server's own log lines containing the token (item paths, ffmpeg command lines; not the plugin's): {len(server_lines)}"
            + (f" | plugin lines: {plugin_lines[:2]}" if plugin_lines else ""))


# ---------------------------------------------------------------- artwork from archives (owner decision 4)
def artwork(main):
    """Images over 10 MB are skipped with a warning; "Use artwork found inside archives" off removes
    the copies at the next restart; on again brings the artwork back at the next refresh."""
    jf = main.jf
    root = os.path.join(WORK, "artwork-test")
    wipe(root)
    stage = os.path.join(root, "stage")
    os.makedirs(stage)
    movies = os.path.join(root, "Movies")
    os.makedirs(movies)
    plain_movie = os.path.join(FIX, "plain", "Movies", "Sintel Test (2010)")
    for f in os.listdir(plain_movie):
        if f.endswith((".mp4", ".mkv")):
            shutil.copyfile(os.path.join(plain_movie, f), os.path.join(stage, "Artwork Test (2001).mp4"))
    small = next(glob.iglob(os.path.join(FIX, "plain", "**", "*.jpg"), recursive=True))
    shutil.copyfile(small, os.path.join(stage, "fanart.jpg"))
    with open(small, "rb") as f:
        head = f.read()
    with open(os.path.join(stage, "poster.jpg"), "wb") as f:
        f.write(head + os.urandom(11 * 1024 * 1024))
    subprocess.run(["zip", "-q", "-0", "-r", os.path.join(movies, "Artwork Test (2001).zip"), "."], cwd=stage, check=True)
    shutil.rmtree(stage)
    mark = main.log_mark()
    jf.add_library("Artwork test", "movies", [movies])
    jf.scan()
    wait_idle(main)
    lib = libraries(jf)["Artwork test"]
    item = next(i for i in jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie",
                                                          "Fields": "Path", "userId": jf.user_id})["Items"])
    images = jf.call("GET", f"/Items/{item['Id']}/Images")
    kinds = sorted(i["ImageType"] for i in images)
    warned = "over the 10 MB limit" in main.logtext(mark) and "poster.jpg" in main.logtext(mark)
    copies = lambda: glob.glob(os.path.join(main.dir, "data", "metadata", "library", "*", "*", "archive-artwork", "*"))  # noqa: E731
    sizes = [os.path.getsize(c) for c in copies()]
    big_skipped = warned and all(sz <= 10 * 1024 * 1024 for sz in sizes)  # a Primary may still come from a screen grab
    small_used = "Backdrop" in kinds
    # Off: copies removed at the next restart.
    set_plugin_config(jf, UseArchiveArtwork=False)
    main.restart()
    removed = not copies()
    # On again: artwork back after a refresh.
    set_plugin_config(main.jf, UseArchiveArtwork=True)
    main.jf.call("POST", f"/Items/{item['Id']}/Refresh", query={"MetadataRefreshMode": "FullRefresh", "ImageRefreshMode": "FullRefresh", "ReplaceAllImages": "true"})
    wait_idle(main)
    deadline = time.time() + 60
    while time.time() < deadline and not copies():
        time.sleep(2)
    back = bool(copies())
    main.jf.call("DELETE", "/Library/VirtualFolders", query={"name": "Artwork test", "refreshLibrary": "false"})
    main.jf.scan()
    wait_idle(main)
    wipe(root)
    ok = big_skipped and small_used and removed and back
    RES.add("Basic", "R5.4-artwork", "PASS" if ok else "FAIL",
            f"11 MB poster skipped with a warning: {big_skipped} (warning {warned}, images {kinds}, copied sizes {sizes}); small fan art used: {small_used}; "
            f"setting off removes the copies at restart: {removed}; on again restores them: {back}")


# ---------------------------------------------------------------- T18
def t18(main):
    jf = main.jf
    lib = libraries(jf)["Movies zip-store"]
    movie = next(i for i in jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie", "Fields": "Path", "userId": jf.user_id})["Items"] if "Sintel" in i["Name"])
    jf.call("POST", f"/UserPlayedItems/{movie['Id']}", query={"userId": jf.user_id})
    results = []
    for what, element, value, port in (("port", "InternalHttpPort", "8099", 8099), ("base URL", "BaseUrl", "/jf", 8096)):
        main.stop()
        saved = open(main.config_path("network.xml")).read()
        main.set_xml("network.xml", element, value)
        main.port = port
        mark = main.log_mark()
        main.start() if what == "port" else start_with_base(main, value)
        item = main.jf.call("GET", f"/Items/{movie['Id']}", query={"userId": main.jf.user_id})
        original = os.path.join(FIX, "plain", "Movies", "Sintel Test (2010)", "Sintel Test (2010).mp4")
        problems, _ = checks.t3_item(main.jf, dict(item, MediaType="Video"), original)
        scanned = "Scan Media Library" in main.logtext(mark) and "Completed" in main.logtext(mark)
        results.append((what, not problems, item["UserData"]["Played"], item["Id"] == movie["Id"], problems[:2]))
        main.stop()
        open(main.config_path("network.xml"), "w").write(saved)
        main.port = 8096
        main.start()
    ok = all(p and played and same for _, p, played, same, _ in results)
    RES.add("Basic", "T18", "PASS" if ok else "FAIL",
            "; ".join(f"{w} changed + restart, no rescan: plays={p}, watched kept={pl}, same item={s}{' ' + str(pr) if pr else ''}"
                      for w, p, pl, s, pr in results))


def start_with_base(server, base):
    import lib as l
    server.stop()
    env = dict(os.environ, JF_PORT=str(server.port))
    subprocess.run([os.path.join(ROOT, "scripts/acceptance/server.sh"), "start", server.dir], env=env,
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    from jf import Jellyfin
    server.jf = Jellyfin(base=f"http://localhost:{server.port}{base}")
    for _ in range(60):
        try:
            server.jf.setup()
            return
        except Exception:  # noqa: BLE001 - waiting for the server
            time.sleep(2)
    raise TimeoutError("server with base URL did not come up")


# ---------------------------------------------------------------- T9 / T19 (live copies)
def live_tree(name, variant):
    """A writable copy of plain/ and of one archived variant, for tests that change files."""
    root = os.path.join(WORK, "live", name)
    wipe(root)
    copytree_w(os.path.join(FIX, "plain"), os.path.join(root, "plain"))
    copytree_w(os.path.join(FIX, "archived", variant), os.path.join(root, variant))
    for dirpath, dirs, files in os.walk(root):
        for n in dirs + files:
            p = os.path.join(dirpath, n)
            os.chmod(p, os.stat(p).st_mode | stat.S_IWUSR)
    return root


def compare_live(jf, root, variant, name):
    libs = libraries(jf)
    diffs = []
    for kind, _ in KINDS:
        a, b = f"{kind} {name} plain", f"{kind} {name} {variant}"
        if a in libs and b in libs:
            plain = dump.library_dump(jf, libs[a]["ItemId"], os.path.join(root, "plain", kind))
            plain = dump.restrict(plain, dump.expected_top_names(os.path.join(root, variant, kind)))
            diffs += [f"{kind}: {d}" for d in dump.compare(plain, dump.library_dump(jf, libs[b]["ItemId"]), basic_mode=True)]
    return diffs


def add_live(jf, root, variant, name):
    for sub in ("plain", variant):
        for kind, ct in KINDS:
            if os.path.isdir(os.path.join(root, sub, kind)):
                jf.add_library(f"{kind} {name} {sub}", ct, [os.path.join(root, sub, kind)], EnableRealtimeMonitor=True)


def wait_monitor(main):
    """Waits out the server's own realtime-monitor delay (ServerConfiguration.LibraryMonitorDelay,
    60 s by default) plus a margin, then for the work it triggers."""
    delay = main.jf.call("GET", "/System/Configuration").get("LibraryMonitorDelay", 60)
    time.sleep(delay + 30)
    wait_idle(main)


def t9(main):
    jf = main.jf
    variant = "zip-store"
    root = live_tree("t9", variant)
    add_live(jf, root, variant, "T9")
    jf.scan()
    wait_idle(main)
    steps = []
    m = lambda *p: os.path.join(root, *p)  # noqa: E731
    # remove
    shutil.rmtree(m("plain", "Movies", "Sintel Test (2010)"))
    os.remove(m(variant, "Movies", "Sintel Test (2010).zip"))
    wait_monitor(main)
    steps.append(("remove", compare_live(jf, root, variant, "T9")))
    # add back
    copytree_w(os.path.join(FIX, "plain", "Movies", "Sintel Test (2010)"), m("plain", "Movies", "Sintel Test (2010)"))
    shutil.copy2(os.path.join(FIX, "archived", variant, "Movies", "Sintel Test (2010).zip"), m(variant, "Movies", "Sintel Test (2010).zip"))
    wait_monitor(main)
    steps.append(("add", compare_live(jf, root, variant, "T9")))
    # replace: the movie gets another subtitle file
    sub = m("plain", "Movies", "Sintel Test (2010)", "Sintel Test (2010).de.srt")
    shutil.copy2(os.path.join(FIX, "plain", "Movies", "Big Buck Test (2008)", "Big Buck Test (2008).en.srt"), sub)
    tmp = m("t9-stage")
    copytree_w(m("plain", "Movies", "Sintel Test (2010)"), tmp)
    subprocess.run(["zip", "-q", "-0", "-r", m(variant, "Movies", "Sintel Test (2010).new.zip"), "."], cwd=tmp, check=True)
    shutil.rmtree(tmp)
    os.replace(m(variant, "Movies", "Sintel Test (2010).new.zip"), m(variant, "Movies", "Sintel Test (2010).zip"))
    wait_monitor(main)
    steps.append(("replace", compare_live(jf, root, variant, "T9")))
    ok = all(not d for _, d in steps)
    RES.add("Basic", "T9", "PASS" if ok else "FAIL",
            "; ".join(f"{s}: {'same as the folder change' if not d else 'differs: ' + d[0]}" for s, d in steps))


def t19(main):
    jf = main.jf
    variant = "zip-store"
    root = live_tree("t19", variant)
    add_live(jf, root, variant, "T19")
    jf.scan()
    wait_idle(main)
    m = lambda *p: os.path.join(root, *p)  # noqa: E731
    steps = []

    def played_state(sub):
        lib = libraries(jf)[f"Movies T19 {sub}"]
        items = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie", "userId": jf.user_id})["Items"]
        return sorted((i["Name"], i["UserData"]["Played"]) for i in items)

    for sub in ("plain", variant):
        lib = libraries(jf)[f"Movies T19 {sub}"]
        for i in jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie", "userId": jf.user_id})["Items"]:
            jf.call("POST", f"/UserPlayedItems/{i['Id']}", query={"userId": jf.user_id})
    # between scans (server monitoring off for this step: realtime monitor sees it anyway, so stop the server)
    main.stop()
    os.rename(m("plain", "Movies", "Sintel Test (2010)"), m("plain", "Movies", "Sintel Renamed (2010)"))
    os.rename(m(variant, "Movies", "Sintel Test (2010).zip"), m(variant, "Movies", "Sintel Renamed (2010).zip"))
    main.start()
    jf = main.jf
    jf.scan()
    wait_idle(main)
    steps.append(("rename between scans", compare_live(jf, root, variant, "T19"), played_state("plain") == played_state(variant)))
    # while running: move into a sub-folder
    os.makedirs(m("plain", "Movies", "Moved"))
    os.makedirs(m(variant, "Movies", "Moved"))
    os.rename(m("plain", "Movies", "Sintel Renamed (2010)"), m("plain", "Movies", "Moved", "Sintel Renamed (2010)"))
    os.rename(m(variant, "Movies", "Sintel Renamed (2010).zip"), m(variant, "Movies", "Moved", "Sintel Renamed (2010).zip"))
    wait_monitor(main)
    steps.append(("move while running", compare_live(jf, root, variant, "T19"), played_state("plain") == played_state(variant)))
    states = f"folder {played_state('plain')} / archive {played_state(variant)}"
    ok = all(not d and w for _, d, w in steps)
    RES.add("Basic", "T19", "PASS" if ok else "FAIL",
            "; ".join(f"{s}: items {'equal the folder result' if not d else 'differ: ' + d[0]}, watch state {'equal' if w else 'DIFFERS'}" for s, d, w in steps)
            + ("" if ok else f"; final watch state: {states}"))


# ---------------------------------------------------------------- T8
def t8(main):
    hidden = "SharpCompress.Compressors.LZMA.LzmaStream"
    main.stop()
    main.env["ARCHIVEFOLDERS_TEST_MISSING_TYPES"] = hidden
    main.start()
    mark = main.log_mark()
    main.jf.scan()
    wait_idle(main)
    st = status(main.jf)
    off = [f"{f['Name']}: {f['Unavailable']}" for f in st.get("Formats", []) if f.get("Unavailable")]
    warned = any("LzmaStream" in w or "LZMA" in w for w in st.get("Warnings", [])) and "LZMA" in main.logtext()
    libs = libraries(main.jf)
    # The hidden decoder is a dependency of the 7z format (7z headers are LZMA-compressed), so the
    # format is every variant that holds 7z archives at any level (variant names say which).
    affected = {v for v in variants() if "7z" in v}
    shown = []
    for v in sorted(affected):
        for kind, _ in KINDS:
            if f"{kind} {v}" in libs:
                items = main.jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs[f"{kind} {v}"]["ItemId"], "Fields": "Path", "userId": main.jf.user_id})["Items"]
                shown += [f"{v}: {i['Name']}" for i in items if MARKER.match(i.get("Path", ""))]
    others = [v for v in variants() if v not in affected]
    t2_ok = t2(main, only=others, label="T8-T2")
    t3_ok = t3(main, only=others, label="T8-T3")
    RES.rows = [r for r in RES.rows if r["test"] not in ("T8-T2", "T8-T3")]
    main.stop()
    main.env.pop("ARCHIVEFOLDERS_TEST_MISSING_TYPES")
    main.start()
    main.jf.scan()
    wait_idle(main)
    ok = bool(off) and warned and not shown and t2_ok and t3_ok
    RES.add("Basic", "T8", "PASS" if ok else "FAIL",
            f"hid {hidden}: formats off {off}, warning in log and on the page {warned}, 7z archives shown {shown or 'none'}; "
            f"other {len(others)} variants: T2 {t2_ok}, T3 {t3_ok} (T3 includes the timing targets)")


# ---------------------------------------------------------------- T4
TREES = ("plain", "archived", "edge")
TREEGUARD = os.path.join(ROOT, "scripts", "treeguard.py")


def treeguard(command, tree, snapshot):
    r = subprocess.run([sys.executable, TREEGUARD, command, os.path.join(FIX, tree), snapshot], capture_output=True, text=True)
    return r.returncode == 0, ((r.stdout + r.stderr).strip().splitlines() or ["no output"])[-1]


def config_snapshot(tree, config):
    return os.path.join(WORK, "treeguard", f"{config}-{tree}.json")


def take_config_snapshots(config):
    """Snapshot after this configuration's permissions are set (chmod changes ctime), before the plugin runs."""
    os.makedirs(os.path.join(WORK, "treeguard"), exist_ok=True)
    for tree in TREES:
        ok, line = treeguard("snapshot", tree, config_snapshot(tree, config))
        if not ok:
            raise RuntimeError(f"treeguard snapshot failed: {line}")


def t4(config):
    """Strict: every field (content, size, mode, owner, mtime, ctime) as it was before the plugin ran."""
    out = []
    ok = True
    for tree in TREES:
        good, line = treeguard("verify", tree, config_snapshot(tree, config))
        ok &= good
        out.append(line)
    return ok, f"{config}: " + "; ".join(out)


def verify_canonical_except_ctime():
    """After the suite restored the permissions it changed: everything but ctime equals the canonical
    snapshots (chmod always moves ctime). Then the canonical snapshots are re-recorded."""
    problems = []
    for tree in TREES:
        canonical = os.path.join(FIX, "snapshots", f"{tree}.json")
        fresh = os.path.join(WORK, "treeguard", f"after-{tree}.json")
        treeguard("snapshot", tree, fresh)
        a, b = json.load(open(canonical)), json.load(open(fresh))
        strip = lambda d: {k: {f: v for f, v in e.items() if f != "ctime_ns"} for k, e in d.items()}  # noqa: E731
        if strip(a) != strip(b):
            problems.append(tree)
    if problems:
        return False, f"fixtures differ from the canonical snapshots beyond ctime in {problems}: NOT re-recorded"
    for tree in TREES:
        shutil.copy(os.path.join(WORK, "treeguard", f"after-{tree}.json"), os.path.join(FIX, "snapshots", f"{tree}.json"))
    return True, "after the run: content, size, mode, owner and mtime equal the canonical snapshots (ctime moved by the suite's chmod); snapshots re-recorded"


def set_fixture_permissions(read_only):
    for tree in ("plain", "archived", "edge"):
        for dirpath, dirs, files in os.walk(os.path.join(FIX, tree)):
            for n in dirs + files + [""]:
                p = os.path.join(dirpath, n) if n else dirpath
                mode = os.stat(p).st_mode
                os.chmod(p, (mode & ~0o222) if read_only else (mode | stat.S_IWUSR))


# ---------------------------------------------------------------- lifecycle: T5, T6, T10, T20
def snapshot(server, name):
    snap = os.path.join(WORK, f"{name}.json")
    subprocess.run([sys.executable, os.path.join(ROOT, "scripts", "treeguard.py"), "snapshot", server.dir, snap, "--names-only"],
                   check=True, capture_output=True)
    return snap


def run_task(server, key, timeout=900):
    task = next(t for t in server.jf.call("GET", "/ScheduledTasks") if t.get("Key") == key)
    server.jf.call("POST", f"/ScheduledTasks/Running/{task['Id']}")
    time.sleep(2)
    deadline = time.time() + timeout
    while time.time() < deadline:
        if next(t for t in server.jf.call("GET", "/ScheduledTasks") if t.get("Key") == key)["State"] == "Idle":
            break
        time.sleep(2)
    wait_idle(server)


def added_paths(server, snap):
    """Paths added since the snapshot, compared like with like: the snapshot was taken with the server
    stopped, so the server is stopped for the comparison (a running server has SQLite -shm/-wal files)."""
    running = server.pid is not None and os.path.exists(f"/proc/{server.pid}")
    if running:
        server.stop()
    try:
        return _added_paths(server, snap)
    finally:
        if running:
            server.start()


def _added_paths(server, snap):
    r = subprocess.run([sys.executable, os.path.join(ROOT, "scripts", "treeguard.py"), "verify", server.dir, snap, "--names-only",
                        "--ignore", "log/*", "--ignore", "stdout.log", "--ignore", "pid"], capture_output=True, text=True)
    return [] if r.returncode == 0 else [l for l in (r.stdout + r.stderr).splitlines() if l.strip()][:15]


def db_archive_rows(server):
    import sqlite3
    db = os.path.join(server.dir, "data", "data", "jellyfin.db")
    if not os.path.isfile(db):
        raise FileNotFoundError(db)
    con = sqlite3.connect(f"file:{db}?mode=ro", uri=True)
    try:
        rows = con.execute("select count(*) from BaseItems where Path like 'http://127.0.0.1:%'").fetchone()[0]
        orphans = con.execute("select count(*) from BaseItems b where b.ParentId is not null and not exists "
                              "(select 1 from BaseItems p where p.Id = b.ParentId)").fetchone()[0]
        return rows, orphans
    finally:
        con.close()


def plain_dump(server):
    libs = libraries(server.jf)
    return {k: dump.library_dump(server.jf, libs[f"{k} plain"]["ItemId"]) for k, _ in KINDS}


def plain_plays(server):
    problems = []
    for kind, _ in KINDS:
        lib = libraries(server.jf)[f"{kind} plain"]
        for i in server.jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "Fields": "Path", "userId": server.jf.user_id, "MediaTypes": "Video,Audio"})["Items"]:
            if i.get("IsFolder"):
                continue
            p, _ = checks.t3_item(server.jf, i, i["Path"])
            problems += p
    return problems


def lifecycle():
    life = Server("life").fresh()
    life.start()
    from lib import use_local_repo
    use_local_repo(life.jf)
    add_variant_libraries(life.jf, "plain")
    # The archive libraries exist before the snapshot, as on a server that installs the plugin:
    # what the server itself makes for a new library (collection folders, loose real files'
    # metadata and trickplay) is not something the plugin added. Without the plugin the server
    # ignores the archives in them.
    for v in ("zip-store", "7z-lzma", "nested-zip-store--tar-gz"):
        add_variant_libraries(life.jf, v)
    life.jf.scan()
    wait_idle(life)
    # Trickplay for plain items is made in the background after a scan; let it finish before the
    # snapshot, so later trickplay of plain items is not mistaken for something the plugin added.
    run_task(life, "RefreshTrickplayImages")
    # A second scan settles the server: the library roots get their poster (the first item with
    # an image) only at a scan after the items have images. Shown without any plugin: a second
    # scan of this exact setup adds those two posters and nothing else (DECISIONS, 2026-12-07).
    life.jf.scan()
    wait_idle(life)
    life.restart()
    dump_before = plain_dump(life)
    life.stop()
    snap = snapshot(life, "life-before")
    life.start()
    mark = life.log_mark()
    install(life, VERSION)
    life.jf.scan()
    wait_idle(life)
    dump_installed = plain_dump(life)
    play_ok = not checks.t3_variant(life.jf, "zip-store")[0]

    # T10: disable/enable. The listener must stop on disable without waiting for the restart.
    port = plugin_config(life.jf)["LoopbackPort"]
    listening_before = _tcp_open("127.0.0.1", port)
    p = plugin(life.jf)
    life.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Disable")
    deadline = time.time() + 75
    while time.time() < deadline and _tcp_open("127.0.0.1", port):
        time.sleep(2)
    listener_off_on_disable = listening_before and not _tcp_open("127.0.0.1", port)
    life.restart()
    rows_disabled, _ = db_archive_rows(life)
    life.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Enable")
    life.restart()
    life.jf.scan()
    wait_idle(life)
    enabled_ok = not any(checks.t2_variant(life.jf, "zip-store").values())
    # upgrade
    lib = libraries(life.jf)["Movies zip-store"]
    movie = next(i for i in life.jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie", "userId": life.jf.user_id})["Items"] if "Sintel" in i["Name"])
    life.jf.call("POST", f"/UserPlayedItems/{movie['Id']}", query={"userId": life.jf.user_id})
    package(UPGRADE)
    install(life, UPGRADE)
    up = plugin(life.jf)
    life.jf.scan()
    wait_idle(life)
    after_up = life.jf.call("GET", f"/Items/{movie['Id']}", query={"userId": life.jf.user_id})
    upgrade_ok = up["Version"].startswith("0.1.1") and up["Status"] == "Active" and after_up["UserData"]["Played"] and not any(checks.t2_variant(life.jf, "zip-store").values())

    # NFO temp folders left behind (a crash between copy and delete) are removed at start-up.
    temp_root = os.path.join(os.environ.get("TMPDIR", "/tmp"), "jellyfin")  # BaseApplicationPaths.TempDirectory
    leftover = os.path.join(temp_root, "archivefolders-nfo-leftover-test")
    os.makedirs(leftover, exist_ok=True)
    open(os.path.join(leftover, "movie.nfo"), "w").write("<movie/>")
    life.restart()
    nfo_temp_cleaned = not os.path.exists(leftover)
    artwork_before = [d for d in glob.glob(os.path.join(life.dir, "data", "metadata", "library", "*", "*", "archive-artwork"))]

    # T5/T6: uninstall through the API. The listener stops at the request, before the restart.
    port = plugin_config(life.jf)["LoopbackPort"]
    listening_before = _tcp_open("127.0.0.1", port)
    p = plugin(life.jf)
    life.jf.call("DELETE", f"/Plugins/{p['Id']}/{p['Version']}")
    time.sleep(3)
    listener_off_on_uninstall = listening_before and not _tcp_open("127.0.0.1", port)
    life.restart()
    artwork_after = [d for d in glob.glob(os.path.join(life.dir, "data", "metadata", "library", "*", "*", "archive-artwork"))]
    RES.add("Basic", "R5.7-listener-lifecycle", "PASS" if listener_off_on_disable and listener_off_on_uninstall and nfo_temp_cleaned and artwork_before and not artwork_after else "FAIL",
            f"listener stops on disable (no restart): {listener_off_on_disable}; on uninstall: {listener_off_on_uninstall}; "
            f"leftover NFO temp folder removed at start-up: {nfo_temp_cleaned}; copied artwork folders before uninstall {len(artwork_before)}, after {len(artwork_after)}")
    life.jf.scan()
    wait_idle(life)
    dump_after = plain_dump(life)
    added = added_paths(life, snap)
    rows, orphans = db_archive_rows(life)
    errors = life.errors(mark, SANDBOX_ERRORS)
    plain_ok = not plain_plays(life)
    tasks = [t["Name"] for t in life.jf.call("GET", "/ScheduledTasks") if "rchive" in t["Name"]]
    t5_ok = dump_before == dump_installed == dump_after
    RES.add("Basic", "T5", "PASS" if t5_ok else "FAIL",
            f"plain library dump before install == after install+scan: {dump_before == dump_installed}; == after uninstall: {dump_before == dump_after}")
    t6_api = not added and rows == 0 and orphans == 0 and not errors and plain_ok and not tasks and play_ok

    # reinstall after uninstall (T10), then manual delete (T6 second half, T20)
    install(life, UPGRADE)
    life.jf.scan()
    wait_idle(life)
    reinstall_ok = not any(checks.t2_variant(life.jf, "zip-store").values())
    RES.add("Basic", "T10", "PASS" if rows_disabled == 0 and enabled_ok and upgrade_ok and reinstall_ok else "FAIL",
            f"disable+restart removes archive items: {rows_disabled == 0} ({rows_disabled} left); enable+scan restores T2: {enabled_ok}; "
            f"upgrade {VERSION} -> {UPGRADE} through the manifest keeps items and watch state: {upgrade_ok}; reinstall after uninstall: {reinstall_ok}")

    life.stop()
    for d in os.listdir(os.path.join(life.dir, "data", "plugins")):
        if d.startswith("Archive Folders"):
            shutil.rmtree(os.path.join(life.dir, "data", "plugins", d))
    life.start()
    mark2 = life.log_mark()
    life.jf.scan()
    wait_idle(life)
    starts_scans = not life.errors(mark2, SANDBOX_ERRORS)
    plays = not plain_plays(life)
    left_rows, _ = db_archive_rows(life)
    # Remedy (R5.3, Basic mode): reinstall and uninstall from the Dashboard.
    install(life, UPGRADE)
    uninstall(life)
    life.jf.scan()
    wait_idle(life)
    rows_after, orphans_after = db_archive_rows(life)
    added_after = added_paths(life, snap)
    RES.add("Basic", "T6", "PASS" if t6_api and starts_scans and plays and rows_after == 0 and not added_after else "FAIL",
            f"uninstall through the API: added paths {added or 'none'}, archive rows {rows}, orphan rows {orphans}, log errors {len(errors)}, "
            f"plain plays {plain_ok}, leftover tasks {tasks or 'none'}; plugin folder deleted by hand: server starts and scans without errors "
            f"{starts_scans}, plain plays {plays}, archive entries left {left_rows} (accepted Basic-mode exception R7.4.3), "
            f"after reinstall+uninstall: rows {rows_after}, added paths {added_after or 'none'}" + (f"; errors: {errors[:2]}" if errors else ""))
    RES.add("Basic", "T20", "PASS" if starts_scans and plays and rows_after == 0 and orphans_after == 0 and not added_after else "FAIL",
            f"after deleting the plugin folder by hand the server starts and scans ({starts_scans}) and plays plain content ({plays}); "
            f"{left_rows} archive entries remained; reinstall + uninstall from the Dashboard removed them: rows {rows_after}, orphans {orphans_after}, added paths {added_after or 'none'}")
    life.stop()


# ---------------------------------------------------------------- T11
def t11():
    lib_root = os.path.join(WORK, "t11-library")
    if not os.path.isdir(lib_root):
        for i in range(120):
            d = os.path.join(lib_root, f"Film {i:03d} (2000)")
            os.makedirs(d)
            shutil.copy2(os.path.join(FIX, "plain", "Movies", "Loose Movie (2015).mkv"), os.path.join(d, f"Film {i:03d} (2000).mkv"))
    times = {}
    for label in ("without", "with", "without", "with"):
        s = Server("t11").fresh()
        s.start()
        if label == "with":
            install(s, VERSION)
        s.jf.add_library("Films", "movies", [lib_root])
        t = time.time()
        s.jf.scan()
        wait_idle(s, settle=3)
        times.setdefault(label, []).append(time.time() - t)
        s.stop()
    a, b = min(times["without"]), min(times["with"])
    diff = (b - a) / a * 100
    RES.add("Basic", "T11", "PASS" if abs(diff) < 10 else "FAIL",
            f"archive-free library of 120 films: scan {a:.1f} s without, {b:.1f} s with the plugin (best of 2 each): {diff:+.1f}%",
            times)


# ---------------------------------------------------------------- T12
def big_tar(path, source, size):
    """A stored tar holding one entry of `size` bytes: the video, then a hole (sparse on disk)."""
    import tarfile
    data = open(source, "rb").read()
    info = tarfile.TarInfo("Huge Movie (2020).mkv")
    info.size = size
    info.mtime = int(time.time())
    with open(path, "wb") as f:
        f.write(info.tobuf(format=tarfile.GNU_FORMAT))
        f.write(data)
        f.seek(size - len(data), 1)
        pad = (512 - size % 512) % 512
        f.write(b"\0" * pad + b"\0" * 1024)


def t12(main):
    root = os.path.join(WORK, "t12")
    wipe(root)
    os.makedirs(os.path.join(root, "huge"))
    os.makedirs(os.path.join(root, "many"))
    src = os.path.join(FIX, "plain", "Movies", "Loose Movie (2015).mkv")
    size = 4 * 1024 ** 3 + 300 * 1024 ** 2
    big_tar(os.path.join(root, "huge", "Huge Movie (2020).tar"), src, size)
    for i in range(500):
        subprocess.run(["zip", "-q", "-0", "-j", os.path.join(root, "many", f"Small {i:03d} (2001).zip"), src], check=True)
    jf = main.jf
    mark = main.log_mark()
    jf.add_library("T12 huge", "movies", [os.path.join(root, "huge")])
    jf.add_library("T12 many", "movies", [os.path.join(root, "many")])
    jf.scan()
    wait_idle(main)
    libs = libraries(jf)
    huge = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs["T12 huge"]["ItemId"], "IncludeItemTypes": "Movie", "Fields": "Path", "userId": jf.user_id})["Items"]
    many = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs["T12 many"]["ItemId"], "IncludeItemTypes": "Movie", "userId": jf.user_id})["Items"]
    play = ["no item"]
    timing = {}
    if huge:
        url = checks.direct_url(dict(huge[0], MediaType="Video"))
        play = []
        data = open(src, "rb").read()
        for label, start, want in (("start", 0, data[:65536]), ("past 4 GiB", 4 * 1024 ** 3 + 12345, b"\0" * 65536),
                                   ("end", size - 65536, b"\0" * 65536)):
            code, body, ttfb = checks._range(jf, url, start, start + 65535)
            timing[label] = round(ttfb, 3)
            if code != 206 or body != want:
                play.append(f"{label}: {code} equal={body == want}")
    errors = main.errors(mark, SANDBOX_ERRORS)
    ok = huge and not play and len(many) == 500 and not errors
    RES.add("Basic", "T12", "PASS" if ok else "FAIL",
            f"4.3 GiB stored tar entry: item {'present' if huge else 'MISSING'}, range reads at start / past 4 GiB / end {'equal' if not play else play} "
            f"(times {timing}); 500 small archives: {len(many)} items, log errors {len(errors)}")


# ---------------------------------------------------------------- T13
def t13():
    """The suite's playback and scan on plain/ vs on the compressed and nested variants, default settings."""
    compressed = [v for v in variants() if checks.timing_class(v) in ("compressed", "nested-compressed", "nested-stored")]
    out = {}
    originals = [os.path.join(dp, f) for dp, _, fs in os.walk(os.path.join(FIX, "plain")) for f in fs if f.endswith((".mkv", ".mp4", ".flac"))]
    for label, vs in (("plain", ["plain"]), ("compressed+nested", compressed)):
        s = Server("t13").fresh()
        s.start()
        install(s, VERSION)
        base = {d: du_mb(os.path.join(s.dir, d)) for d in ("data", "cache")}
        tmp_before = du_mb("/tmp")
        for v in vs:
            add_variant_libraries(s.jf, v)
        s.jf.scan()
        wait_idle(s)
        for v in vs:
            if v != "plain":
                checks.t3_variant(s.jf, v)
        wait_idle(s)
        plugin_owned = du_mb(os.path.join(s.dir, "data", "plugins")) + sum(
            os.path.getsize(os.path.join(s.dir, "config", "plugins", "configurations", f)) / 1024 / 1024
            for f in os.listdir(os.path.join(s.dir, "config", "plugins", "configurations")) if "ArchiveFolders" in f) \
            if os.path.isdir(os.path.join(s.dir, "config", "plugins", "configurations")) else 0
        growth = sum(du_mb(os.path.join(s.dir, d)) - base[d] for d in base) + max(0.0, du_mb("/tmp") - tmp_before)
        copies = find_media_copies([s.dir, "/tmp", "/var/tmp"], originals, exclude=[FIX, os.path.join(WORK, "live"), os.path.join(WORK, "nested-off-control"), os.path.join(WORK, "t11-library"), os.path.join(WORK, "t12")])
        # Artwork copied from archives into item metadata folders (owner decision 4): reported
        # separately from the 50 MB bookkeeping cap; it is still part of the growth figure above.
        artwork = sum(os.path.getsize(os.path.join(d, f)) for d in glob.glob(os.path.join(s.dir, "data", "metadata", "library", "*", "*", "archive-artwork"))
                      for f in os.listdir(d))
        out[label] = {"growth_mb": round(growth, 1), "plugin_owned_mb": round(plugin_owned, 2), "peak_rss_mb": s.peak_rss_mb(), "media_copies": copies[:5],
                      "artwork_bytes": artwork, "status_artwork_bytes": status(s.jf).get("ArtworkBytes")}
        s.stop()
    c, p = out["compressed+nested"], out["plain"]
    ok = (c["plugin_owned_mb"] < 50 and c["growth_mb"] - p["growth_mb"] <= 50 and not c["media_copies"]
          and c["peak_rss_mb"] is not None and p["peak_rss_mb"] is not None and c["peak_rss_mb"] <= p["peak_rss_mb"] + 256)
    RES.add("Basic", "T13", "PASS" if ok else "FAIL",
            f"plugin-owned on disk {c['plugin_owned_mb']} MB (cap 50); data/cache/temp growth {c['growth_mb']} MB vs {p['growth_mb']} MB on plain/ "
            f"(allowed +50); extracted media copies found: {c['media_copies'] or 'none'}; peak memory {c['peak_rss_mb']:.0f} MB vs "
            f"{p['peak_rss_mb']:.0f} MB on plain/ (allowed +256); artwork copied from archives {c['artwork_bytes']:,} bytes "
            f"(settings page reports {c['status_artwork_bytes']}; not part of the 50 MB bookkeeping cap)", out)


# ---------------------------------------------------------------- T15
def t15(main):
    if not os.path.isdir(T15_DIR):
        RES.add("Basic", "T15", "FAIL", f"cannot run: third-party archives not found at {T15_DIR} (docs/TEST_DATA.md says how to fetch them)")
        return
    probe = os.path.join(ROOT, "src", "ArchiveFolders.Probe", "bin", "Release", "net10.0", "ArchiveFolders.Probe.dll")
    r = subprocess.run([sys.executable, os.path.join(ROOT, "scripts", "t15", "run.py"), T15_DIR, probe, os.path.join(OUT, "T15_RESULTS.md")],
                       capture_output=True, text=True)
    library_line = (r.stdout.strip().splitlines() or ["no output"])[-1]
    # Control: the same archives extracted by the reference tools into plain folders. The server
    # logs probe errors for non-media files with media extensions (e.g. `.bin`) whether or not
    # they come from an archive; an archive item's error only counts if its plain twin has none.
    control = os.path.join(WORK, "t15-control")
    wipe(control)
    os.makedirs(control)
    for dirpath, _, files in os.walk(T15_DIR):
        for name in sorted(files):
            src = os.path.join(dirpath, name)
            rel = os.path.relpath(dirpath, T15_DIR)
            dest = os.path.join(control, rel, re.sub(r"\.[^.]+$", "", name) + " (extracted)")
            os.makedirs(dest, exist_ok=True)
            subprocess.run(["7z", "x", "-y", "-pnone", f"-o{dest}", src], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
    mark = main.log_mark()
    main.jf.add_library("T15", None, [T15_DIR])
    main.jf.add_library("T15 control", None, [control])
    main.jf.scan()
    wait_idle(main)
    probe_error = re.compile(r'Error in "([^"]+)" for "([^"]+)"')

    def key(line):
        m = probe_error.search(line)
        # Real files log their path, archive items their name: compare the lowercase stem.
        return (m.group(1), os.path.splitext(os.path.basename(m.group(2)))[0].lower()) if m else None

    all_errors = main.errors(mark, SANDBOX_ERRORS)
    in_control = {key(e) for e in all_errors if control in e}
    # Errors on real files in the collection (not archives) are the server's own business.
    errors = [e for e in all_errors
              if control not in e and not (key(e) and key(e) in in_control)
              and not ((m := probe_error.search(e)) and m.group(2).startswith(T15_DIR + "/"))]
    ok = r.returncode == 0 and not errors
    RES.add("Basic", "T15", "PASS" if ok else "FAIL",
            f"archive library (shared by both modes) against the reference tools: {library_line}; plugin scan of the same "
            f"archives as a library: log errors on archive items not also logged for their extracted twins {len(errors)}"
            + (f" ({errors[0][:160]})" if errors else "")
            + f"; errors the server logs for the same content as plain files: {len(all_errors) - len(errors)}")


# ---------------------------------------------------------------- main
def copytree_w(src, dst):
    """Copies a fixture tree as a writable scratch copy (the fixtures themselves are read-only)."""
    shutil.copytree(src, dst)
    subprocess.run(["chmod", "-R", "u+w", dst], check=True)


def wipe(root):
    """Deletes a scratch tree, even one copied from the read-only fixtures."""
    if os.path.lexists(root):
        subprocess.run(["chmod", "-R", "u+w", root], check=True)
        shutil.rmtree(root)


def guarded(test, *args):
    """Runs one test; a crash is that test's FAIL (with the error), and the suite goes on."""
    name = "T" + test.__name__[1:] if re.fullmatch(r"t\d+", test.__name__) else {"listener": "R5.7-listener", "artwork": "R5.4-artwork"}.get(test.__name__, test.__name__)
    try:
        return test(*args)
    except Exception as ex:  # noqa: BLE001 - any crash is a failure of this test
        import traceback
        log(traceback.format_exc())
        stop_servers(keep=args[0] if args else None)
        RES.rows = [r for r in RES.rows if not (r["mode"] == "Basic" and r["test"] == name)]
        RES.add("Basic", name, "FAIL", f"the test crashed: {type(ex).__name__}: {ex}")
        return None


def main_block(config):
    """Everything that runs on the main server. Returns the main server."""
    main = t1() if config == "read-only" else None
    if main is None:
        REPO.start()
        main = Server("main").fresh()
        main.start()
        install(main, VERSION)
    if config == "read-only":
        t16(main)
    setup_main_libraries(main)
    if config == "read-only":
        # T17 last: its replace-all refreshes change items (plain included) that the others compare.
        for test in (t2, t3, listener, artwork, t7, t14, t18, t19, t9, t8, t12, t15, t17):
            guarded(test, main)
    else:
        ok2 = t2(main, label="T2-writable")
        ok3 = t3(main, label="T3-writable")
        RES.rows = [r for r in RES.rows if r["test"] not in ("T2-writable", "T3-writable")]
        log(f"writable configuration: T2 {ok2}, T3 {ok3}")
    return main


# ---------------------------------------------------------------- T4 with the fixtures untouched
def t4_untouched():
    """The plugin scans and plays every archived variant and the edge cases on fixtures the harness
    has not moved, copied over or chmodded since the canonical snapshots were checked (ctime
    included); afterwards the fixtures must still equal those snapshots strictly, ctime included.
    Runs before anything else changes permissions (set_fixture_permissions moves ctime)."""
    package(VERSION)
    REPO.start()
    s = Server("untouched").fresh()
    s.start()
    try:
        install(s, VERSION)
        for v in variants():
            add_variant_libraries(s.jf, v)
        s.jf.add_library("Edge", "movies", [os.path.join(FIX, "edge")])
        s.jf.scan()
        wait_idle(s)
        problems = []
        played = 0
        for v in variants():
            p, summary = checks.t3_variant(s.jf, v)
            problems += [f"{v}: {x}" for x in p]
            played += summary.get("items", 0) if summary else 0
        wait_idle(s)
    finally:
        s.stop()
    lines = []
    good = True
    for tree in TREES:
        ok, line = treeguard("verify", tree, os.path.join(FIX, "snapshots", f"{tree}.json"))
        good = good and ok
        lines.append(line)
    RES.add("Basic", "T4-untouched", "PASS" if good and not problems else "FAIL",
            f"{len(variants())} variants + edge scanned, {played} media items read at start/middle/end (+ transcode/remux), "
            f"playback problems {problems[:3] or 'none'}; no chmod, move or write by the harness; strict verify against the "
            f"canonical snapshots, ctime included: " + "; ".join(lines))
    return good


def guarded_untouched():
    try:
        return t4_untouched()
    except Exception as ex:  # noqa: BLE001
        import traceback
        log(traceback.format_exc())
        stop_servers()
        RES.add("Basic", "T4-untouched", "FAIL", f"crashed: {ex}")
        return True  # nothing points at the fixtures having changed; the strict T4 still runs


def run(selected):
    full_mode_not_run()
    configs = os.environ.get("ACC_CONFIGS", "read-only writable").split()
    t4_parts = []
    for tree in TREES:
        good, line = treeguard("verify", tree, os.path.join(FIX, "snapshots", f"{tree}.json"))
        if not good:
            raise SystemExit(f"fixtures do not match their snapshots before the run ({line}); fix that first")
    if not guarded_untouched():
        raise SystemExit("T4-untouched: the fixtures changed while the plugin read them untouched; stop and fix the cause")
    try:
        for config in configs:
            set_fixture_permissions(read_only=(config == "read-only"))
            take_config_snapshots(config)
            main = main_block(config)
            # The lifecycle, T11 and T13 servers use the same port: the main server must be down.
            main.stop()
            if config == "read-only":
                for test in (lifecycle, t11, t13):
                    try:
                        if test is not lifecycle:
                            # The lifecycle's upgrade replaced dist/ with the upgrade version.
                            package(VERSION)
                        test()
                    except Exception as ex:  # noqa: BLE001
                        import traceback
                        log(traceback.format_exc())
                        stop_servers()
                        RES.add("Basic", "T" + test.__name__[1:] if test is not lifecycle else "T5", "FAIL", f"crashed: {ex}")
            main.stop()
            t4_parts.append(t4(config))
            if not t4_parts[-1][0]:
                break
    finally:
        set_fixture_permissions(read_only=False)
        t4_parts.append(verify_canonical_except_ctime())
        REPO.stop()
        # Never leave a test server behind on a crash.
        subprocess.run(["pkill", "-f", f"jellyfin.dll --datadir {WORK}/"], check=False)
    ok = len(t4_parts) == len(configs) + 1 and all(p[0] for p in t4_parts)
    RES.add("Basic", "T4", "PASS" if ok else "FAIL", " | ".join(p[1] for p in t4_parts) or "did not run")
    # A test that could not run counts as failing (spec section 3).
    done = {r["test"] for r in RES.rows if r["mode"] == "Basic"}
    for n in range(1, 21):
        if f"T{n}" not in done:
            RES.add("Basic", f"T{n}", "FAIL", "did not run: the suite stopped before it (see run.log)")


def _terminated(signum, frame):
    # A stopped suite must still restore fixture permissions and stop its servers: turning the
    # signal into SystemExit runs every `finally` on the way out (a bare SIGTERM skips them).
    raise SystemExit(f"terminated by signal {signum}")


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, _terminated)
    signal.signal(signal.SIGHUP, _terminated)
    run(sys.argv[1:])
