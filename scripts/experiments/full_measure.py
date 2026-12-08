"""Stage 3 measurements for kickoff 4 (separate views). One server at a time, on port 8096.

  memory      peak server memory (VmHWM) vs library size: no plugin (plain films), Basic (zip
              films), Full (zip films in a view), at several sizes
  helpers     processes beside the server for 1, 10 and 40 views; what happens when the crash
              guard dies (restarted by the 30 s check) and when the server is then killed
  throughput  a large ordinary file read through a view vs directly (file level, 8 GB, larger
              than the page cache), and a ~1 GB video streamed by Jellyfin from a Full library vs
              a plain control (time to first byte, throughput)

Usage: python3 scripts/experiments/full_measure.py memory|helpers|throughput [sizes...]
Prints JSON; data under /var/tmp/measure (never the fixtures; zips are hard links of one copy).
"""
import json
import os
import random
import shutil
import signal
import subprocess
import sys
import time
import urllib.request

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
import lib as L  # noqa: E402
from jf import AUTH  # noqa: E402

M = "/var/tmp/measure"
ZIP = os.path.join(L.FIX, "archived", "zip-store", "Movies", "Sintel Test (2010).zip")
MKV = os.path.join(L.FIX, "plain", "Movies", "Loose Movie (2015).mkv")


def status_of(pid):
    out = {}
    for line in open(f"/proc/{pid}/status"):
        k, _, v = line.partition(":")
        if k in ("VmHWM", "VmRSS"):
            out[k] = int(v.split()[0]) // 1024
    return out


def full_on(server, names=None):
    jf = server.jf
    st = L.status(jf)
    last = st.get("LastSwitch")
    todo = names or [l["Name"] for l in st["Libraries"] if not l["Full"]]
    t = time.time()
    jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": todo, "Full": True})
    while True:
        time.sleep(2)
        st = L.status(jf)
        if not st.get("Switching") and st.get("LastSwitch") != last:
            break
    L.wait_idle(server)
    return round(time.time() - t, 1), st["LastSwitch"]


def make_films(root, n, kind):
    """n films: hard links of one private copy (no disk space, fixtures untouched)."""
    if os.path.isdir(root):
        return
    os.makedirs(root)
    src = os.path.join(M, "src-" + kind)
    if not os.path.exists(src):
        os.makedirs(M, exist_ok=True)
        shutil.copy2(ZIP if kind == "zip" else MKV, src)
        os.chmod(src, 0o644)
    for i in range(n):
        name = f"Film {i:05d} ({1950 + i % 70})"
        if kind == "zip":
            os.link(src, os.path.join(root, name + ".zip"))
        else:
            os.makedirs(os.path.join(root, name))
            os.link(src, os.path.join(root, name, name + ".mkv"))


def memory(sizes):
    out = []
    repo = L.Repo()
    repo.start()
    try:
        for n in sizes:
            for arm in ("no plugin", "Basic", "Full"):
                kind = "plain" if arm == "no plugin" else "zip"
                root = os.path.join(M, f"{kind}-{n}")
                make_films(root, n, kind)
                s = L.Server("measure").fresh()
                s.start()
                if arm != "no plugin":
                    L.install(s, "0.1.0.0")
                s.jf.add_library("Films", "movies", [root])
                t = time.time()
                s.jf.scan()
                L.wait_idle(s)
                scan_s = round(time.time() - t, 1)
                row = {"films": n, "arm": arm, "scan_s": scan_s, "after_scan": status_of(s.pid)}
                if arm == "Full":
                    row["switch_s"], row["switch"] = full_on(s)
                    row["after_switch"] = status_of(s.pid)
                # One rescan and one read of every 10th film through the server, then the peak.
                s.jf.scan()
                L.wait_idle(s)
                items = s.jf.items(IncludeItemTypes="Movie")
                for it in items[::10]:
                    req = urllib.request.Request(s.jf.base + f"/Videos/{it['Id']}/stream?static=true",
                                                 headers={"Authorization": AUTH + f', Token="{s.jf.token}"', "Range": "bytes=0-1048575"})
                    urllib.request.urlopen(req, timeout=60).read()
                st = status_of(s.pid)
                row.update(items=len(items), final=st)
                try:
                    p = L.status(s.jf)
                    row["plugin_budget_peak_mb"] = round(p.get("MemoryPeakBytes", 0) / 1048576, 1)
                except Exception:  # noqa: BLE001 - no plugin
                    pass
                s.stop()
                print(json.dumps(row), file=sys.stderr, flush=True)
                out.append(row)
    finally:
        repo.stop()
    return out


def helper_processes(pid):
    """Processes that are not the server: its children and any fusermount3."""
    kids = subprocess.run(["pgrep", "-P", str(pid), "-a"], capture_output=True, text=True).stdout.splitlines()
    fm = subprocess.run(["pgrep", "-a", "fusermount3"], capture_output=True, text=True).stdout.splitlines()
    kids = [k for k in kids if "ffmpeg" not in k and "ffprobe" not in k]
    return kids, fm


def helpers():
    out = {}
    repo = L.Repo()
    repo.start()
    s = L.Server("measure").fresh()
    try:
        s.start()
        L.install(s, "0.1.0.0")
        for count in (1, 10, 40):
            have = len(L.libraries(s.jf))
            for i in range(have, count):
                root = os.path.join(M, f"views-{i:02d}")
                make_films(root, 3, "zip")
                s.jf.add_library(f"Lib {i:02d}", "movies", [root])
            s.jf.scan()
            L.wait_idle(s)
            full_on(s)
            kids, fm = helper_processes(s.pid)
            mounts = sum(1 for line in open("/proc/self/mountinfo") if "fuse.archivefolders" in line)
            out[f"{count} views"] = {"mounts": mounts, "server children": kids, "fusermount3": fm, "threads": len(os.listdir(f"/proc/{s.pid}/task"))}
        guard = [k for k in helper_processes(s.pid)[0] if "archivefolders-guard" in k]
        gpid = int(guard[0].split()[0])
        os.kill(gpid, signal.SIGKILL)
        t = time.time()
        back = None
        while time.time() - t < 90:
            g = [k for k in helper_processes(s.pid)[0] if "archivefolders-guard" in k]
            if g:
                back = round(time.time() - t, 1)
                break
            time.sleep(1)
        logged = "crash guard had stopped" in s.logtext()
        os.kill(s.pid, signal.SIGKILL)
        t = time.time()
        while time.time() - t < 20 and any("fuse.archivefolders" in line for line in open("/proc/self/mountinfo")):
            time.sleep(0.5)
        left = sum(1 for line in open("/proc/self/mountinfo") if "fuse.archivefolders" in line)
        views = os.path.join(s.dir, "data", "data", "archive-folders", "views")
        links = sum(1 for d in os.listdir(views) for e in os.listdir(os.path.join(views, d)) if os.path.islink(os.path.join(views, d, e)))
        out["guard killed"] = {"restarted after s": back, "logged": logged,
                               "then server kill -9: mounts left after": left, "links at the view paths": links, "seconds": round(time.time() - t, 1)}
    finally:
        s.stop()
        repo.stop()
    return out


def read_rate(path, total=None, block=1 << 20):
    t = time.time()
    fd = os.open(path, os.O_RDONLY)
    first = os.read(fd, block)
    ttfb = time.time() - t
    n = len(first)
    while True:
        b = os.read(fd, block)
        if not b:
            break
        n += len(b)
    os.close(fd)
    took = time.time() - t
    return {"bytes": n, "first_MiB_ms": round(ttfb * 1000, 2), "MB_s": round(n / took / 1e6, 1), "s": round(took, 1)}


def seeks(path, count=200, size=65536):
    sz = os.path.getsize(path)
    rnd = random.Random(1)
    fd = os.open(path, os.O_RDONLY)
    t = time.time()
    for _ in range(count):
        os.pread(fd, size, rnd.randrange(0, sz - size))
    os.close(fd)
    return round((time.time() - t) / count * 1000, 3)


def throughput():
    out = {}
    root = os.path.join(M, "big")
    x = os.path.join(root, "Movies")
    ctrl = os.path.join(M, "big-control")
    os.makedirs(x, exist_ok=True)
    big = os.path.join(x, "big.bin")
    if not os.path.exists(big):
        subprocess.run(["sh", "-c", f"head -c 8G /dev/urandom > '{big}'"], check=True)
    video = os.path.join(x, "Long Film (2020)", "Long Film (2020).mkv")
    if not os.path.exists(video):
        os.makedirs(os.path.dirname(video))
        subprocess.run(["ffmpeg", "-v", "error", "-stream_loop", "330", "-i", MKV, "-c", "copy", video], check=True)
    if not os.path.exists(ctrl):
        os.makedirs(os.path.join(ctrl, "Long Film (2020)"))
        os.link(video, os.path.join(ctrl, "Long Film (2020)", "Long Film (2020).mkv"))
    repo = L.Repo()
    repo.start()
    s = L.Server("measure").fresh()
    try:
        s.start()
        L.install(s, "0.1.0.0")
        s.jf.add_library("Big", "movies", [x])
        s.jf.add_library("Control", "movies", [ctrl])
        s.jf.scan()
        L.wait_idle(s)
        full_on(s, ["Big"])
        v = L.libraries(s.jf)["Big"]["Locations"][0]
        # File level. 8 GB > the 6 GB container: each pass reads mostly from disk. Order alternates.
        rows = []
        for rnd in range(2):
            for label, path in (("direct", big), ("view", os.path.join(v, "big.bin"))) if rnd == 0 else (("view", os.path.join(v, "big.bin")), ("direct", big)):
                r = read_rate(path)
                r["seek_64KiB_ms"] = seeks(path)
                r["path"] = label
                rows.append(r)
                print(json.dumps(r), file=sys.stderr, flush=True)
        out["file 8 GB sequential + 200 random 64 KiB reads"] = rows
        out["video size MB"] = round(os.path.getsize(video) / 1e6, 1)
        # Jellyfin level: the same video streamed (static) from the Full library and the control.
        auth = AUTH + f', Token="{s.jf.token}"'
        http = []
        for rnd in range(3):
            for name in ("Big", "Control") if rnd % 2 == 0 else ("Control", "Big"):
                lib = L.libraries(s.jf)[name]
                item = next(i for i in s.jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie", "Fields": "Path", "userId": s.jf.user_id})["Items"]
                            if i["Path"].endswith("Long Film (2020).mkv"))  # Jellyfin also lists big.bin as a film
                t = time.time()
                resp = urllib.request.urlopen(urllib.request.Request(s.jf.base + f"/Videos/{item['Id']}/stream?static=true", headers={"Authorization": auth}), timeout=600)
                first = resp.read(65536)
                ttfb = time.time() - t
                n = len(first)
                while True:
                    b = resp.read(1 << 20)
                    if not b:
                        break
                    n += len(b)
                took = time.time() - t
                http.append({"library": name, "ttfb_ms": round(ttfb * 1000, 1), "MB_s": round(n / took / 1e6, 1), "bytes": n})
                print(json.dumps(http[-1]), file=sys.stderr, flush=True)
        out["jellyfin static stream, ~1 GB video (page cache warm after the first pass)"] = http
    finally:
        s.stop()
        repo.stop()
    return out


if __name__ == "__main__":
    what = sys.argv[1]
    L.package("0.1.0.0")  # the current build
    if what == "memory":
        res = memory([int(a) for a in sys.argv[2:]] or [100, 400, 1600])
    elif what == "helpers":
        res = helpers()
    else:
        res = throughput()
    out = os.path.join(L.ROOT, "docs", "bench", time.strftime("%Y-%m-%d") + f"-full-measure-{what}.json")
    with open(out, "w") as f:
        json.dump(res, f, indent=1)
    print(json.dumps(res, indent=1))
