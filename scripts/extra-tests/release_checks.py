#!/usr/bin/env python3
"""Release checks on fresh servers.

A  install through a repository manifest (served locally); the plugin's image reaches the server.
B  download tweak: off by default (Jellyfin's own answers), on (original bytes), off again.
C  "Mode for all libraries": Full for every library through the periodic check alone, a library
   and a library folder added later follow, the same folder in two libraries is never served in
   Basic mode; back to per library keeps the modes; Basic for every library switches back all,
   a partly switched library included.

usage: release_checks.py <dist dir> <results.json>
(dist dir: the zip and a manifest.json that names it, served as the repository on port 8097)
"""
import http.server
import json
import os
import shutil
import socketserver
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/mt-acc")
import lib  # noqa: E402

DIST, OUT = sys.argv[1], sys.argv[2]
GUID = "5beb5bdc-8eab-4c7b-af95-22a14a9763f4"
REPO = "http://127.0.0.1:8097"
with open(os.path.join(DIST, "manifest.json")) as f:
    ENTRY = json.load(f)[0]["versions"][0]
PLUGIN_DIR = tempfile.mkdtemp(prefix="af-release-")
R = {}


def log(msg):
    print(time.strftime("%H:%M:%S"), msg, flush=True)


def serve(directory):
    handler = lambda *a, **k: http.server.SimpleHTTPRequestHandler(*a, directory=directory, **k)  # noqa: E731
    socketserver.TCPServer.allow_reuse_address = True
    httpd = socketserver.TCPServer(("127.0.0.1", 8097), handler)
    threading.Thread(target=httpd.serve_forever, daemon=True).start()
    return httpd


def raw(jf, path, token=None):
    req = urllib.request.Request(jf.base + path, headers={"Authorization": f'MediaBrowser Token="{token or jf.token}"'})
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            return r.status, r.read()
    except urllib.error.HTTPError as e:
        return e.code, b""


def config(jf, **changes):
    cfg = jf.call("GET", f"/Plugins/{GUID}/Configuration")
    cfg.update(changes)
    jf.call("POST", f"/Plugins/{GUID}/Configuration", cfg)


def install(s):
    jf = s.jf
    jf.call("POST", "/Repositories", [{"Name": "local test repository", "Url": REPO + "/manifest.json", "Enabled": True}])
    pkgs = jf.call("GET", "/Packages")
    ours = [p for p in pkgs if (p.get("guid") or p.get("Guid") or p.get("Id") or "").replace("-", "") == GUID.replace("-", "")]
    jf.call("POST", f"/Packages/Installed/{urllib.parse.quote('Archive Folders')}",
            query={"assemblyGuid": GUID, "version": ENTRY["version"], "repositoryUrl": REPO + "/manifest.json"})
    for _ in range(60):
        time.sleep(2)
        if any(p["Name"] == "Archive Folders" for p in jf.call("GET", "/Plugins")):
            break
    s.stop()
    s.start()
    return ours


def test_a():
    log("A: install through the manifest")
    s = lib.Server("release-a").fresh()
    s.start()
    ours = install(s)
    jf = s.jf
    plugin = [p for p in jf.call("GET", "/Plugins") if p["Name"] == "Archive Folders"][0]
    code, body = raw(jf, f"/Plugins/{plugin['Id']}/{plugin['Version']}/Image")
    from PIL import Image
    import io
    img = Image.open(io.BytesIO(body)) if code == 200 else None
    R["A install"] = {
        "catalogue entry": {k: ours[0].get(k) for k in ("name", "owner", "imageUrl")} if ours else None,
        "installed": {k: plugin.get(k) for k in ("Name", "Version", "Status", "HasImage")},
        "plugin image": f"HTTP {code}" + (f", {img.format} {img.size[0]}x{img.size[1]}" if img else ""),
        "mode after install": lib.status(jf).get("Mode"),
        "config defaults": {k: v for k, v in jf.call("GET", f"/Plugins/{GUID}/Configuration").items() if k in ("DownloadTweak", "FullModeForAll", "ForceBasicMode")},
    }
    return s


def test_b(s):
    log("B: download tweak")
    jf = s.jf
    lib.set_mode("Basic")
    for v in ("plain", "zip-store", "tar-gz"):
        root = "/tmp/mt/plain" if v == "plain" else f"/tmp/mt/archived/{v}"
        jf.add_library(f"HomeVideos {v}", "homevideos", [f"{root}/HomeVideos"])
        jf.add_library(f"Books {v}", "books", [f"{root}/Books"])
    jf.scan()
    lib.wait_idle(s)
    libs = lib.libraries(jf)

    def first(name, kind, title):
        return [i for i in jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs[name]["ItemId"], "IncludeItemTypes": kind,
                                                            "userId": jf.user_id, "Fields": "Path"})["Items"] if i["Name"] == title][0]

    picks = {f"{t} {v}": first(f"{lib_} {v}", t, n) for v in ("zip-store", "tar-gz")
             for lib_, t, n in (("HomeVideos", "Photo", "IMG_0001"), ("Books", "Book", "Epub Book"))}
    originals = {"Photo": open("/tmp/mt/plain/HomeVideos/Holiday 2020/IMG_0001.jpg", "rb").read(),
                 "Book": open("/tmp/mt/plain/Books/Book Author/Epub Book.epub", "rb").read()}

    def round_(label):
        out = {}
        for k, it in picks.items():
            code, body = raw(jf, f"/Items/{it['Id']}/Download")
            out[k] = f"HTTP {code}" + (", original bytes" if code == 200 and body == originals[k.split()[0]] else "")
        R.setdefault("B download tweak", {})[label] = out

    round_("default (tweak off)")
    config(jf, DownloadTweak=True)
    round_("tweak on")
    config(jf, DownloadTweak=False)
    round_("tweak off again")


def wait_for(jf, cond, limit, label):
    t = time.time()
    while time.time() - t < limit:
        st = lib.status(jf)
        if cond(st):
            return round(time.time() - t)
        time.sleep(5)
    log(f"timed out waiting: {label}")
    return None


def films(jf, library):
    lid = lib.libraries(jf)[library]["ItemId"]
    its = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lid, "IncludeItemTypes": "Movie", "Fields": "Path", "userId": jf.user_id})["Items"]
    return sorted(f"{i['Name']} ({'Basic' if lib.MARKER.match(i.get('Path', '')) else 'path'})" for i in its)


def all_full(st):
    libs = st.get("Libraries") or []
    return bool(libs) and all(l["Full"] for l in libs) and not st.get("Switching")


def test_c():
    log("C: mode for all libraries")
    lib.set_mode("Full")
    s = lib.Server("release-c").fresh()
    s.start(PLUGIN_DIR)
    jf = s.jf
    jf.add_library("L1", "movies", ["/tmp/mf/a/Movies", "/tmp/mf/b/Movies"])
    jf.add_library("L2", "movies", ["/tmp/mf/shared/Movies"])
    jf.add_library("L3", "movies", ["/tmp/mf/shared/Movies"])
    jf.scan()
    lib.wait_idle(s)
    res = {"before": {n: films(jf, n) for n in ("L1", "L2", "L3")}}
    config(jf, FullModeForAll=True)
    res["seconds until every library is in Full mode (periodic check only)"] = wait_for(jf, all_full, 300, "all full")
    lib.wait_idle(s)
    res["reason shown"] = lib.status(jf).get("Reason")
    res["after Full for all"] = {n: films(jf, n) for n in ("L1", "L2", "L3")}
    res["views"] = sorted((v["Source"], v["State"]) for v in lib.status(jf).get("Views") or [])

    jf.call("POST", "/Library/VirtualFolders", {"LibraryOptions": {"PathInfos": [{"Path": "/tmp/mf/c/Films"}], "EnableRealtimeMonitor": False,
                                                                     "TypeOptions": [], "MetadataSavers": []}},
            {"name": "L4", "collectionType": "movies", "refreshLibrary": "true"})
    res["seconds until a library added later is in Full mode"] = wait_for(jf, all_full, 300, "L4 full")
    jf.call("POST", "/Library/VirtualFolders/Paths", {"Name": "L1", "PathInfo": {"Path": "/tmp/mf/d/More"}}, query={"refreshLibrary": "true"})
    time.sleep(5)
    res["seconds until a folder added later is in Full mode"] = wait_for(jf, all_full, 300, "L1 folder full")
    jf.scan()
    lib.wait_idle(s)
    res["after additions"] = {n: films(jf, n) for n in ("L1", "L2", "L3", "L4")}
    res["check: no item anywhere is served through Basic mode"] = not any("(Basic)" in f for fs in res["after additions"].values() for f in fs)

    config(jf, FullModeForAll=False)
    time.sleep(70)
    res["back to per library: libraries stay in Full mode"] = all_full(lib.status(jf))
    # A partly switched library: a folder added while choosing per library stays in Basic mode.
    jf.call("POST", "/Library/VirtualFolders/Paths", {"Name": "L4", "PathInfo": {"Path": "/tmp/mf/inplace/Movies"}}, query={"refreshLibrary": "true"})
    time.sleep(70)
    lib.wait_idle(s)
    res["L4 partly in Full mode"] = [l for l in lib.status(jf)["Libraries"] if l["Name"] == "L4"][0]
    config(jf, ForceBasicMode=True)
    res["seconds until every library is back in Basic mode"] = wait_for(
        jf, lambda st: all(not any("archive-folders/views" in x for x in l["Locations"]) for l in st["Libraries"]) and not st.get("Switching"), 300, "all basic")
    lib.wait_idle(s)
    st = lib.status(jf)
    res["after Basic for all"] = {"libraries": [(l["Name"], l["Full"], l["Locations"]) for l in st["Libraries"]], "views": st.get("Views"),
                                  "fuse mounts left": [l for l in open("/proc/mounts") if "archivefolders" in l]}
    config(jf, ForceBasicMode=False)
    s.stop()
    R["C mode for all libraries"] = res


if __name__ == "__main__":
    subprocess.run(["unzip", "-q", os.path.join(DIST, urllib.parse.urlparse(ENTRY["sourceUrl"]).path.lstrip("/")), "-d", PLUGIN_DIR], check=True)
    # The local repository serves the package and the logo; the catalogue's imageUrl points at it.
    repo = "/tmp/local-repo"
    shutil.rmtree(repo, ignore_errors=True)
    shutil.copytree(DIST, repo)
    shutil.copy(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "images", "logo.png"), os.path.join(repo, "logo.png"))
    manifest = json.load(open(os.path.join(repo, "manifest.json")))
    manifest[0]["imageUrl"] = REPO + "/logo.png"
    json.dump(manifest, open(os.path.join(repo, "manifest.json"), "w"), indent=2)
    httpd = serve(repo)
    try:
        s = test_a()
        test_b(s)
        s.stop()
        test_c()
    except Exception as e:  # noqa: BLE001
        R["ERROR"] = repr(e)
        raise
    finally:
        v = subprocess.run(["python3", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "treeguard.py"), "verify", "/tmp/mf", "/tmp/mf.snap.json"], capture_output=True, text=True)
        w = subprocess.run(["python3", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "treeguard.py"), "verify", "/tmp/mt/archived", "/tmp/mt-archived.snap.json"], capture_output=True, text=True)
        R["treeguard"] = [v.stdout.strip(), w.stdout.strip()]
        json.dump(R, open(OUT, "w"), indent=1)
        httpd.shutdown()
