#!/usr/bin/env python3
"""Leaving Full mode or the plugin never costs the user a library folder, watch state or a cover.

One library with two folders, in Full mode; one folder's real folder goes away the way a network
share does (missing, or an empty mount point). Then Full mode is turned off, Basic mode is chosen
for every library, the plugin is disabled, or uninstalled. The library must keep both folders, and
the films of the missing folder their items, played marks and favourites; once the folder is back
everything is there and Full mode can be left.

Basic mode: a library scan while the folder is away keeps its items, as Jellyfin does for ordinary files.

Covers: a cover a person set stays, on a library with archives and on one without; covers the
server drew stay for libraries without archives and go for libraries with them.

Crash: the server is killed in Full mode, again and again; each time the links to the real folders
must be back within 15 seconds (ADR 0004 section 7), and the server's process and port must be gone.
Every second time the server is reading through its views as fast as it can (a scan, and many
downloads) when it is killed. Records how soon.

usage: leaving.py OUT.json [part ...]     parts: off empty basic disable uninstall scan covers crash
env:   AF_PLUGIN_DIR (unpacked plugin), CRASHES (rounds of the crash part, 20)
"""
import base64
import glob
import hashlib
import io
import json
import os
import shutil
import signal
import socket
import subprocess
import sys
import threading
import time
import urllib.request
import zipfile

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/mt-acc")
import lib  # noqa: E402
from PIL import Image  # noqa: E402

lib.set_mode("Full")
OUT, PARTS = sys.argv[1], sys.argv[2:] or ["off", "empty", "basic", "disable", "uninstall", "scan", "covers", "crash"]
PLUGIN_DIR = os.environ.get("AF_PLUGIN_DIR", "/tmp/plugin")
BASE = "/tmp/lv"
HERE, SHARE = f"{BASE}/disk/Films", f"{BASE}/share/Films"
R = {}


def film():
    path = os.path.join("/tmp", "lv-film.mkv")
    if not os.path.exists(path):
        subprocess.run([os.environ["FFMPEG"], "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=4",
                        "-f", "lavfi", "-i", "sine=duration=4", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", path], check=True)
    return path


def make():
    away(False)
    shutil.rmtree(BASE, ignore_errors=True)
    for folder, tag in ((HERE, "Disk"), (SHARE, "Share"), (f"{BASE}/plain/Films", "Only")):
        os.makedirs(f"{folder}/{tag} Plain (2002)")
        shutil.copy2(film(), f"{folder}/{tag} Plain (2002)/{tag} Plain (2002).mkv")
        if tag != "Only":
            with zipfile.ZipFile(f"{folder}/{tag} Zip (2001).zip", "w", zipfile.ZIP_STORED) as z:
                z.write(film(), f"{tag} Zip (2001).mkv")


def away(gone, empty=False):
    """The share is not mounted: its folder is missing, or an empty mount point."""
    hidden = f"{BASE}/share.unmounted"
    if gone:
        os.rename(f"{BASE}/share", hidden)
        if empty:
            os.makedirs(SHARE)
    elif os.path.isdir(hidden):
        shutil.rmtree(f"{BASE}/share", ignore_errors=True)
        os.rename(hidden, f"{BASE}/share")


def folders(jf, name="Films"):
    return sorted(lib.libraries(jf)[name].get("Locations") or [])


def state(jf, name="Films"):
    """Every film of the library with its marks."""
    items = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib.libraries(jf)[name]["ItemId"], "IncludeItemTypes": "Movie",
                                             "Fields": "Path", "userId": jf.user_id, "enableUserData": "true"})["Items"]
    return {i["Name"]: (i["UserData"]["Played"], i["UserData"]["IsFavorite"]) for i in items}


def marks(jf):
    for i in jf.items(IncludeItemTypes="Movie"):
        if "Zip" in i["Name"] or "Plain" in i["Name"]:
            jf.call("POST", f"/UserPlayedItems/{i['Id']}", query={"userId": jf.user_id})
            jf.call("POST", f"/UserFavoriteItems/{i['Id']}", query={"userId": jf.user_id})


def switched(jf, last, limit=600):
    t = time.time()
    while time.time() - t < limit:
        time.sleep(2)
        st = lib.status(jf)
        if not st.get("Switching") and st.get("LastSwitch") != last:
            return st.get("LastSwitch")
    return "(no switch within the time limit)"


def switch(s, full):
    last = lib.status(s.jf).get("LastSwitch")
    s.jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": ["Films"], "Full": full, "InPlace": False})
    out = switched(s.jf, last)
    lib.wait_idle(s)
    return out


def in_full_mode(name):
    make()
    s = lib.Server(name).fresh()
    s.start(PLUGIN_DIR)
    s.jf.add_library("Films", "movies", [HERE, SHARE])
    s.jf.scan()
    lib.wait_idle(s)
    marks(s.jf)
    on = switch(s, True)
    before = state(s.jf)
    assert len(before) == 4 and all(p and f for p, f in before.values()), (on, before)
    return s, before


def judge(part, checks, data):
    R[part] = {"verdict": "PASS" if all(checks.values()) else "FAIL", "checks": checks, **data}
    print(part, json.dumps(R[part], indent=1, default=str), flush=True)


def kept(jf):
    """The missing folder is still a folder of the library: its view (or link), or the real folder."""
    locs = folders(jf)
    return len(locs) == 2 and any("share" in p or os.path.realpath(p).startswith(f"{BASE}/share") or "/views/" in p for p in locs if p != HERE)


def part_off(empty=False):
    s, before = in_full_mode("leave-empty" if empty else "leave-off")
    away(True, empty)
    out = switch(s, False)
    while_gone, locs = state(s.jf), folders(s.jf)
    s.jf.scan()
    lib.wait_idle(s)
    checks = {"no folder lost": kept(s.jf), "the reachable folder switched": HERE in locs,
              "films and marks of the missing folder kept": {k: v for k, v in while_gone.items() if "Share" in k} == {k: v for k, v in before.items() if "Share" in k},
              "the outcome says what is wrong": "share/Films" in out and ("cannot be reached" in out or "is empty" in out)}
    away(False)
    back = switch(s, False)
    checks["back: library on its two real folders"] = folders(s.jf) == sorted([HERE, SHARE])
    checks["back: all films, all marks"] = state(s.jf) == before
    s.stop()
    judge("empty" if empty else "off", checks, {"outcome": out, "folders while gone": locs, "films while gone": while_gone, "outcome once back": back})


def part_basic():
    s, before = in_full_mode("leave-basic")
    away(True)
    last = lib.status(s.jf).get("LastSwitch")
    lib.set_plugin_config(s.jf, ForceBasicMode=True)
    out = switched(s.jf, last)
    time.sleep(70)
    tries = s.logtext().count("Basic mode is forced in the settings; switching")
    checks = {"no folder lost": kept(s.jf), "films and marks kept": state(s.jf) == before, "not tried again every 30 seconds": tries == 1}
    away(False)
    s.stop()
    judge("basic", checks, {"outcome": out, "tries in 70 s": tries})


def part_disable():
    s, before = in_full_mode("leave-disable")
    away(True)
    p = lib.plugin(s.jf)
    s.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Disable")
    time.sleep(45)
    lib.wait_idle(s, plugin_signals=False)
    checks = {"disabled: no folder lost": kept(s.jf)}
    locs = folders(s.jf)
    away(False)
    s.restart()
    s.jf.scan()
    lib.wait_idle(s, plugin_signals=False)
    off = state(s.jf)
    checks["disabled and back: ordinary films of both folders with their marks"] = {k: v for k, v in off.items() if "Plain" in k} == {k: v for k, v in before.items() if "Plain" in k}
    lib.wait_plugin_updates(s)
    s.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Enable")
    s.restart()
    s.jf.scan()
    time.sleep(20)
    lib.wait_idle(s)
    s.jf.scan()
    lib.wait_idle(s)
    checks["enabled again: every film is back"] = sorted(state(s.jf)) == sorted(before)
    checks["enabled again: marks of the missing folder's ordinary film kept"] = state(s.jf).get("Share Plain (2002)") == (True, True)
    s.stop()
    judge("disable", checks, {"folders while disabled": locs, "films while disabled": off})


def part_uninstall():
    s, before = in_full_mode("leave-uninstall")
    away(True)
    p = lib.plugin(s.jf)
    s.jf.call("DELETE", f"/Plugins/{p['Id']}/{p['Version']}")
    checks = {"uninstalled: no folder lost": kept(s.jf)}
    locs = folders(s.jf)
    said = [l[60:] for l in s.logtext().splitlines() if "still uses" in l]
    checks["the log says how to finish"] = any(SHARE in l and "Dashboard > Libraries" in l for l in said)
    s.restart()
    s.jf.scan()
    away(False)
    s.jf.scan()
    lib.wait_idle(s, plugin_signals=False)
    now = state(s.jf)
    checks["uninstalled and back: ordinary films of both folders with their marks"] = {k: v for k, v in now.items() if "Plain" in k} == {k: v for k, v in before.items() if "Plain" in k}
    left = glob.glob(os.path.join(s.dir, "data", "data", "archive-folders", "**"), recursive=True)
    s.stop()
    judge("uninstall", checks, {"folders after": locs, "said": said, "left on disk": [x.replace(s.dir, "") for x in left], "films after": now})


def part_scan():
    make()
    s = lib.Server("leave-scan").fresh()
    s.start(PLUGIN_DIR)
    s.jf.add_library("Films", "movies", [HERE, SHARE])
    s.jf.scan()
    lib.wait_idle(s)
    marks(s.jf)
    before, checks = state(s.jf), {}
    for empty in (False, True):
        kind = "empty" if empty else "missing"
        away(True, empty)
        s.jf.scan()
        lib.wait_idle(s)
        checks[f"{kind}: every film and mark kept through a scan"] = state(s.jf) == before
        away(False)
        s.jf.scan()
        lib.wait_idle(s)
        checks[f"{kind}: and after it is back"] = state(s.jf) == before
    os.remove(f"{SHARE}/Share Zip (2001).zip")
    s.jf.scan()
    lib.wait_idle(s)
    checks["an archive that is really deleted goes"] = sorted(state(s.jf)) == sorted(k for k in before if k != "Share Zip (2001)")
    s.stop()
    judge("scan", checks, {"films": before})


def part_covers():
    make()
    s = lib.Server("leave-covers").fresh()
    s.start(PLUGIN_DIR)
    jf = s.jf
    for name, path in (("Archives", HERE), ("Archives own cover", SHARE), ("Ordinary", f"{BASE}/plain/Films"), ("Ordinary own cover", f"{BASE}/plain/Films")):
        jf.add_library(name, "movies", [path])
    for _ in range(3):
        jf.scan()
        lib.wait_idle(s)
    buf = io.BytesIO()
    Image.new("RGB", (960, 540), (180, 40, 40)).save(buf, "PNG")
    for name in ("Archives own cover", "Ordinary own cover"):
        urllib.request.urlopen(urllib.request.Request(
            f"{jf.base}/Items/{lib.libraries(jf)[name]['ItemId']}/Images/Primary", data=base64.b64encode(buf.getvalue()), method="POST",
            headers={"Authorization": f'MediaBrowser Token="{jf.token}"', "Content-Type": "image/png"}))

    def cover(name):
        item = lib.libraries(jf)[name]["ItemId"]
        info = [i for i in jf.call("GET", f"/Items/{item}/Images") if i["ImageType"] == "Primary"]
        return hashlib.sha256(open(info[0]["Path"], "rb").read()).hexdigest() if info and os.path.exists(info[0]["Path"]) else None

    names = ("Archives", "Archives own cover", "Ordinary", "Ordinary own cover")
    before = {n: cover(n) for n in names}
    p = lib.plugin(jf)
    jf.call("DELETE", f"/Plugins/{p['Id']}/{p['Version']}")
    after = {n: cover(n) for n in names}
    own = hashlib.sha256(buf.getvalue()).hexdigest()
    checks = {"every library had a cover": all(before.values()),
              "covers a person set stay": after["Archives own cover"] == after["Ordinary own cover"] == own,
              "the drawn cover of a library without archives stays": after["Ordinary"] == before["Ordinary"],
              "the drawn cover of a library with archives goes": after["Archives"] is None}
    s.restart()
    for _ in range(2):
        jf.scan()
        lib.wait_idle(s, plugin_signals=False)
    checks["and the server draws a new one"] = cover("Archives") is not None
    s.stop()
    judge("covers", checks, {})


def mounted():
    with open("/proc/self/mountinfo") as f:
        return {line.split()[4] for line in f}


def free_dead_server(views):
    """What only root can do, for the sake of the next round: ends every FUSE connection and unmounts the views."""
    subprocess.run("mount -t fusectl none /sys/fs/fuse/connections; for a in /sys/fs/fuse/connections/*/abort; do echo 1 > $a; done; "
                   "umount /sys/fs/fuse/connections", shell=True, check=False)
    for v in views:
        subprocess.run(["umount", "-l", v], check=False, stderr=subprocess.DEVNULL)
    time.sleep(2)


def read_hard(s, stop):
    """The server reads films through its views, many at once, until told to stop."""
    ids = [i["Id"] for i in s.jf.items(IncludeItemTypes="Movie")]
    base, token = s.jf.base, s.jf.token

    def reader(n):
        while not stop.is_set():
            try:
                urllib.request.urlopen(urllib.request.Request(f"{base}/Videos/{ids[n % len(ids)]}/stream?static=true",
                                                              headers={"Authorization": f'MediaBrowser Token="{token}"'}), timeout=5).read()
            except (OSError, ValueError):
                time.sleep(0.05)
    for n in range(12):
        threading.Thread(target=reader, args=(n,), daemon=True).start()
    s.jf.call("POST", "/Library/Refresh")
    time.sleep(1.5)


def gone(pid):
    """Really gone: no thread left (a zombie nobody has collected yet does not count), and the port free."""
    try:
        tasks = [t for t in os.listdir(f"/proc/{pid}/task") if not open(f"/proc/{pid}/task/{t}/stat").read().rsplit(") ", 1)[1].startswith(("Z", "X"))]
    except FileNotFoundError:
        tasks = []
    with socket.socket() as c:
        c.settimeout(1)
        return not tasks and c.connect_ex(("127.0.0.1", 8096)) != 0


def part_crash():
    s, _ = in_full_mode("leave-crash")
    views = folders(s.jf)
    rounds = []
    for n in range(int(os.environ.get("CRASHES", "20"))):
        if n:
            s.start()
        deadline = time.time() + 60
        while time.time() < deadline and not set(views) <= mounted():
            time.sleep(0.2)
        was_mounted, stop, pid = set(views) <= mounted(), threading.Event(), s.pid
        if n % 2:
            read_hard(s, stop)
        os.kill(pid, signal.SIGKILL)
        t, down, back = time.time(), {}, {}
        while time.time() - t < 15 and len(back) < len(views):
            now = mounted()
            for v in views:
                if v in now:
                    continue  # not touched: a dead view may never answer
                down.setdefault(v, time.time() - t)
                if os.path.islink(v):
                    back.setdefault(v, time.time() - t)
            time.sleep(0.0005)
        stop.set()
        while time.time() - t < 15 and not gone(pid):
            time.sleep(0.1)
        rounds.append({"reading": bool(n % 2), "views mounted before": was_mounted, "process and port gone": gone(pid), "seconds until then": round(time.time() - t, 1), "links back": sorted(os.readlink(v) for v in back) == sorted([HERE, SHARE]) and all(map(os.listdir, back)),
                       "seconds from the kill to the links": [round(back[v], 3) for v in back],
                       "seconds from the unmount to the link": [round(back[v] - down[v], 4) for v in back if v in down]})
        print(n, json.dumps(rounds[-1]), flush=True)
        if not rounds[-1]["process and port gone"]:
            free_dead_server(views)  # or nothing after this could run
        time.sleep(1)
    s.stop()
    judge("crash", {"views were mounted before every kill": all(r["views mounted before"] for r in rounds),
                    "links back after every kill": all(r["links back"] for r in rounds),
                    "the dead server is gone after every kill": all(r["process and port gone"] for r in rounds)}, {"rounds": rounds})


for part in PARTS:
    try:
        part_off(True) if part == "empty" else globals()[f"part_{part}"]()
    except Exception as e:  # noqa: BLE001 - record and carry on with the next part
        R[part] = {"verdict": "ERROR", "error": repr(e)[:600]}
        print(part, R[part], flush=True)
    finally:
        away(False)
        with open(OUT, "w") as f:
            json.dump(R, f, indent=1)
print({k: v["verdict"] for k, v in R.items()})
sys.exit(any(v["verdict"] != "PASS" for v in R.values()))
