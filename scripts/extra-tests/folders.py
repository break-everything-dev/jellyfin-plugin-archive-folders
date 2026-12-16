#!/usr/bin/env python3
"""Full mode with several folders per library, and Basic/Full overlap on the same folder.

A  one library, three folders (two of them named "Movies"): Full mode on gives three distinct
   views, all mounted, every film present, no Basic-mode items left; a fourth folder added while
   the library is in Full mode; Full mode off again.
B  one real folder in two libraries, Full mode for one of them only.
C  nested folders: library Outer = X, library Inner = X/Sub; Full mode for Outer only.
D  in place (advanced): the view sits on the real folder itself; Basic mode must not also act.

usage: mt_folders.py <results.json>
"""
import json
import os
import shutil
import subprocess
import sys
import time
import zipfile

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/mt-acc")
import lib  # noqa: E402

lib.set_mode("Full")
BASE = "/tmp/mf"
PLUGIN_DIR = os.environ.get("AF_PLUGIN_DIR", "/tmp/plugin")
SAMPLE = "/tmp/mt/plain/Movies/MOV Film (2004)/MOV Film (2004).mov"
OUT = sys.argv[1]
R = {}


def log(msg):
    print(time.strftime("%H:%M:%S"), msg, flush=True)


def film_zip(folder, title):
    os.makedirs(folder, exist_ok=True)
    with zipfile.ZipFile(os.path.join(folder, f"{title}.zip"), "w", zipfile.ZIP_STORED) as z:
        z.write(SAMPLE, f"{title}.mov")


def film_plain(folder, title):
    os.makedirs(os.path.join(folder, title), exist_ok=True)
    shutil.copy2(SAMPLE, os.path.join(folder, title, f"{title}.mov"))


def films(jf, library):
    lid = lib.libraries(jf)[library]["ItemId"]
    its = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lid, "IncludeItemTypes": "Movie",
                                           "Fields": "Path", "userId": jf.user_id})["Items"]
    return sorted((i["Name"], "basic" if lib.MARKER.match(i.get("Path", "")) else "path") for i in its)


def mounts():
    out = []
    for line in open("/proc/mounts"):
        dev, mp, fstype = line.split()[:3]
        if fstype == "fuse.archivefolders":
            out.append((mp.replace("\\040", " "), fstype, dev))
    return out


def locations(jf, library):
    return lib.libraries(jf)[library].get("Locations") or []


def switch(s, names, full, in_place=False):
    jf = s.jf
    last = lib.status(jf).get("LastSwitch")
    jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": names, "Full": full, "InPlace": in_place})
    deadline = time.time() + 1800
    while time.time() < deadline:
        time.sleep(2)
        st = lib.status(jf)
        if not st.get("Switching") and st.get("LastSwitch") != last:
            break
    lib.wait_idle(s)
    return lib.status(jf).get("LastSwitch")


def lib_status(jf):
    st = lib.status(jf)
    return {"mode": st.get("Mode"), "libraries": st.get("Libraries"),
            "views": [{k: v.get(k) for k in ("Source", "MountPoint", "State")} for v in st.get("Views") or []]}


def scan(s):
    s.jf.scan()
    lib.wait_idle(s)


def fresh_server(name):
    s = lib.Server(name).fresh()
    s.start(PLUGIN_DIR)
    return s


def test_a():
    log("A: three folders in one library")
    a, b, c, d = (f"{BASE}/a/Movies", f"{BASE}/b/Movies", f"{BASE}/c/Films", f"{BASE}/d/More")
    s = fresh_server("folders-a")
    jf = s.jf
    jf.add_library("Multi", "movies", [a, b, c])
    scan(s)
    res = {"films in Basic mode": films(jf, "Multi")}
    res["switch on"] = switch(s, ["Multi"], True)
    locs = locations(jf, "Multi")
    st = lib_status(jf)
    res["locations after Full on"] = locs
    res["status after Full on"] = st
    res["fuse mounts"] = mounts()
    res["films in Full mode"] = films(jf, "Multi")
    view_sources = sorted(v["Source"] for v in st["views"] if v["State"] == "up")
    mounted = {m[0] for m in mounts()}
    res["check: three distinct views, one per folder, all mounted"] = (
        len(locs) == 3 and len(set(locs)) == 3 and view_sources == sorted([a, b, c])
        and all(l in mounted for l in locs))
    res["check: every film present, none through Basic mode"] = (
        [n for n, _ in res["films in Full mode"]] == [n for n, _ in res["films in Basic mode"]]
        and all(k == "path" for _, k in res["films in Full mode"]))
    # A folder added while the library is in Full mode (Dashboard > Libraries > Manage folders).
    jf.call("POST", "/Library/VirtualFolders/Paths", {"Name": "Multi", "PathInfo": {"Path": d}}, query={"refreshLibrary": "true"})
    time.sleep(10)
    lib.wait_idle(s)
    scan(s)
    res["locations after adding a 4th folder"] = locations(jf, "Multi")
    res["status after adding a 4th folder"] = lib_status(jf)
    res["films after adding a 4th folder"] = films(jf, "Multi")
    res["switch off"] = switch(s, ["Multi"], False)
    res["locations after Full off"] = locations(jf, "Multi")
    res["fuse mounts after Full off"] = mounts()
    res["films after Full off"] = films(jf, "Multi")
    s.stop()
    R["A multi-folder library"] = res


def test_b():
    log("B: one folder in two libraries, Full mode for one")
    x = f"{BASE}/shared/Movies"
    s = fresh_server("folders-b")
    jf = s.jf
    jf.add_library("One", "movies", [x])
    jf.add_library("Two", "movies", [x])
    scan(s)
    res = {"One before": films(jf, "One"), "Two before": films(jf, "Two")}
    res["switch One on"] = switch(s, ["One"], True)
    res["One locations"] = locations(jf, "One")
    res["Two locations"] = locations(jf, "Two")
    res["status"] = lib_status(jf)
    res["One after switch"] = films(jf, "One")
    res["Two after switch (before any scan)"] = films(jf, "Two")
    scan(s)
    res["One after a scan"] = films(jf, "One")
    res["Two after a scan"] = films(jf, "Two")
    res["check: folder served by both modes at once"] = (
        any(k == "basic" for _, k in res["Two after a scan"]) and any(n.startswith("Shared Zip") and k == "path" for n, k in res["One after a scan"]))
    res["check: Two lost its archive film when One switched"] = not any(n.startswith("Shared Zip") for n, _ in res["Two after switch (before any scan)"])
    s.stop()
    R["B same folder in two libraries"] = res


def test_c():
    log("C: nested folders in two libraries")
    outer = f"{BASE}/nest/Movies"
    inner = f"{outer}/Sub"
    s = fresh_server("folders-c")
    jf = s.jf
    jf.add_library("Outer", "movies", [outer])
    jf.add_library("Inner", "movies", [inner])
    scan(s)
    res = {"Outer before": films(jf, "Outer"), "Inner before": films(jf, "Inner")}
    res["switch Outer on"] = switch(s, ["Outer"], True)
    res["status"] = lib_status(jf)
    res["Outer after switch"] = films(jf, "Outer")
    res["Inner after switch (before any scan)"] = films(jf, "Inner")
    scan(s)
    res["Outer after a scan"] = films(jf, "Outer")
    res["Inner after a scan"] = films(jf, "Inner")
    s.stop()
    R["C nested folders"] = res


def test_d():
    log("D: in place")
    x = f"{BASE}/inplace/Movies"
    s = fresh_server("folders-d")
    jf = s.jf
    jf.add_library("InPlace", "movies", [x])
    scan(s)
    res = {"before": films(jf, "InPlace")}
    res["switch on in place"] = switch(s, ["InPlace"], True, in_place=True)
    res["locations"] = locations(jf, "InPlace")
    res["status"] = lib_status(jf)
    res["what the server sees in the folder"] = sorted(os.listdir(x))
    scan(s)
    res["after a scan"] = films(jf, "InPlace")
    res["check: no duplicates and no Basic-mode items"] = (
        len(res["after a scan"]) == len({n for n, _ in res["after a scan"]}) and all(k == "path" for _, k in res["after a scan"]))
    res["switch off"] = switch(s, ["InPlace"], False)
    res["after off"] = films(jf, "InPlace")
    s.stop()
    R["D in place"] = res


def make():
    shutil.rmtree(BASE, ignore_errors=True)
    film_zip(f"{BASE}/a/Movies", "Alpha Zip (2001)")
    film_plain(f"{BASE}/a/Movies", "Alpha Plain (2002)")
    film_zip(f"{BASE}/b/Movies", "Bravo Zip (2003)")
    film_zip(f"{BASE}/c/Films", "Charlie Zip (2004)")
    film_zip(f"{BASE}/d/More", "Delta Zip (2005)")
    film_zip(f"{BASE}/shared/Movies", "Shared Zip (2010)")
    film_plain(f"{BASE}/shared/Movies", "Shared Plain (2011)")
    film_zip(f"{BASE}/nest/Movies", "Outer Zip (2020)")
    film_zip(f"{BASE}/nest/Movies/Sub", "Inner Zip (2021)")
    film_zip(f"{BASE}/inplace/Movies", "Inplace Zip (2030)")
    film_plain(f"{BASE}/inplace/Movies", "Inplace Plain (2031)")


TG = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "treeguard.py")

if __name__ == "__main__":
    make()
    subprocess.run(["python3", TG, "snapshot", BASE, "/tmp/mf.snap.json"], check=True)
    for t in (test_a, test_b, test_c, test_d):
        try:
            t()
        except Exception as e:  # noqa: BLE001 - record and carry on with the next test
            R[t.__name__ + " ERROR"] = repr(e)
            log(f"{t.__name__} failed: {e!r}")
        with open(OUT, "w") as f:
            json.dump(R, f, indent=1)
    v = subprocess.run(["python3", TG, "verify", BASE, "/tmp/mf.snap.json"], capture_output=True, text=True)
    R["treeguard verify"] = (v.returncode, v.stdout[-2000:] + v.stderr[-2000:])
    with open(OUT, "w") as f:
        json.dump(R, f, indent=1)
