"""Smoke test of the Full mode switch (ADR 0004) on a throwaway server: a movies library with plain
films and zip films in Basic mode; played, favourite and a playlist; Full mode on through the
plugin's API; checks of paths, ids, user data and playlist; pass-through writes and the
archive-owned rule through the view; Full mode off again. Works on a copy of the fixtures under
/var/tmp, never on the fixtures. Prints one JSON report.

Usage: python3 scripts/experiments/full_switch_smoke.py [--keep]
"""
import base64
import errno
import json
import os
import shutil
import subprocess
import sys
import time
import urllib.parse

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
import lib as L  # noqa: E402

WORK = "/var/tmp/smoke-switch"
X = os.path.join(WORK, "media", "Movies")


def wait_switch(jf, last, timeout=900):
    deadline = time.time() + timeout
    time.sleep(2)
    while time.time() < deadline:
        st = L.status(jf)
        if not st.get("Switching") and st.get("LastSwitch") != last:
            return st
        time.sleep(2)
    raise TimeoutError("switch did not finish")


def key(path):
    """The movie's place relative to the real library folder, in either mode: a Basic item's URL
    carries the archive's real path (base64url), a view path maps through the view folder."""
    if L.MARKER.match(path):
        segs = path.split("/")
        archive = base64.urlsafe_b64decode(segs[4] + "=" * (-len(segs[4]) % 4)).decode()
        return os.path.relpath(os.path.dirname(archive), X) + "/" + "/".join(urllib.parse.unquote(s) for s in segs[5:])
    for root in (X, "/views/"):
        i = path.find(root)
        if i >= 0:
            rest = path[i + len(root):]
            return rest.split("/", 2)[2] if root == "/views/" else rest.lstrip("/")
    return path


def movies(jf):
    return {key(i["Path"]): i for i in jf.items(IncludeItemTypes="Movie") if i.get("Path")}


def user_state(jf, item_id):
    d = jf.call("GET", f"/Items/{item_id}", query={"userId": jf.user_id})["UserData"]
    return {"Played": d.get("Played"), "IsFavorite": d.get("IsFavorite"), "PlaybackPositionTicks": d.get("PlaybackPositionTicks")}


def playlist_entries(jf, pid):
    return sorted(key(i.get("Path") or "") for i in jf.call("GET", f"/Playlists/{pid}/Items", query={"userId": jf.user_id, "Fields": "Path"})["Items"])


def errno_of(fn):
    try:
        fn()
        return 0
    except OSError as e:
        return e.errno


def snapshot(jf, pid):
    m = movies(jf)
    return {
        "movies": sorted(m),
        "paths": sorted(i["Path"] for i in m.values()),
        "state": {k: user_state(jf, v["Id"]) for k, v in sorted(m.items())},
        "playlist": playlist_entries(jf, pid),
        "locations": L.libraries(jf)["Films"]["Locations"],
    }


def main():
    keep = "--keep" in sys.argv
    shutil.rmtree(WORK, ignore_errors=True)
    os.makedirs(X)
    shutil.copytree(os.path.join(L.FIX, "plain", "Movies"), os.path.join(X, "plain"))
    shutil.copytree(os.path.join(L.FIX, "archived", "zip-store", "Movies"), os.path.join(X, "zip"))
    subprocess.run(["chmod", "-R", "u+w", WORK], check=True)

    L.package("0.1.0.0")
    repo = L.Repo()
    repo.start()
    server = L.Server("smoke-switch").fresh()
    report = {}
    try:
        jf = server.start()
        L.install(server, "0.1.0.0")
        jf = server.jf
        jf.add_library("Films", "movies", [X])
        jf.scan()
        L.wait_idle(server)
        st = L.status(jf)
        report["start"] = {"Mode": st["Mode"], "FullAvailable": st["FullAvailable"], "ListenerPort": st["ListenerPort"], "Reason": st["Reason"]}

        m = movies(jf)
        plain = next(k for k in m if k.startswith("plain/") and "Big Buck" in k)
        inside = next(k for k in m if L.MARKER.match(m[k]["Path"]) and "Sintel" in k)
        jf.call("POST", f"/UserPlayedItems/{m[plain]['Id']}", query={"userId": jf.user_id})
        jf.call("POST", f"/UserFavoriteItems/{m[inside]['Id']}", query={"userId": jf.user_id})
        jf.call("POST", f"/UserPlayedItems/{m[inside]['Id']}", query={"userId": jf.user_id})
        pid = jf.call("POST", "/Playlists", {"Name": "Smoke", "Ids": [m[plain]["Id"], m[inside]["Id"]], "UserId": jf.user_id, "MediaType": "Video"})["Id"]
        report["basic"] = snapshot(jf, pid)
        ids_basic = {k: v["Id"] for k, v in m.items()}

        t0 = time.time()
        last = L.status(jf).get("LastSwitch")
        jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": ["Films"], "Full": True, "InPlace": False})
        st = wait_switch(jf, last)
        report["switch_on_s"] = round(time.time() - t0, 1)
        report["after_on_status"] = {"Mode": st["Mode"], "LastSwitch": st["LastSwitch"], "Views": st["Views"], "CrashGuard": st["CrashGuard"], "ListenerPort": st["ListenerPort"]}
        report["full"] = snapshot(jf, pid)
        v = report["full"]["locations"][0]
        with open("/proc/mounts") as f:
            report["mounted"] = any(line.split()[1] == v for line in f)
        report["ids_kept"] = sum(1 for k, i in movies(jf).items() if ids_basic.get(k) == i["Id"])

        # Pass-through and the archive-owned rule (R7.3).
        nfo = os.path.join(v, "plain", "written-through-view.nfo")
        with open(nfo, "w") as f:
            f.write("<movie/>")
        report["write_reaches_x"] = os.path.exists(os.path.join(X, "plain", "written-through-view.nfo"))
        os.rename(nfo, nfo + ".renamed")
        report["rename_reaches_x"] = os.path.exists(os.path.join(X, "plain", "written-through-view.nfo.renamed"))
        os.remove(nfo + ".renamed")
        report["delete_reaches_x"] = not os.path.exists(os.path.join(X, "plain", "written-through-view.nfo.renamed"))
        report["x_change_shows_in_v"] = (open(os.path.join(X, "plain", "from-x.txt"), "w").close() or True) and os.path.exists(os.path.join(v, "plain", "from-x.txt"))
        os.remove(os.path.join(X, "plain", "from-x.txt"))
        zip_folder = os.path.join(v, "zip", "Sintel Test (2010)")
        report["archive_rules"] = {
            "rmdir archive entry": errno.errorcode.get(errno_of(lambda: os.rmdir(zip_folder)), "ok"),
            "rename archive entry": errno.errorcode.get(errno_of(lambda: os.rename(zip_folder, zip_folder + " x")), "ok"),
            "write inside": errno.errorcode.get(errno_of(lambda: open(os.path.join(zip_folder, "new.nfo"), "w")), "ok"),
            "unlink inside": errno.errorcode.get(errno_of(lambda: os.remove(os.path.join(zip_folder, os.listdir(zip_folder)[0]))), "ok"),
            "move folder holding archives": errno.errorcode.get(errno_of(lambda: os.rename(os.path.join(v, "zip"), os.path.join(v, "zip2"))), "ok"),
        }
        root = st["ViewsRoot"]
        report["views_root_on_disk"] = subprocess.run(["sudo", "find", L.REALROOT + root if L.realroot_mounted() else root, "-xdev", "-printf", "%y %s %p\n"], capture_output=True, text=True).stdout.splitlines()
        report["views_root_du_kib"] = subprocess.run(["du", "-skx", root], capture_output=True, text=True).stdout.split()[0:1]

        t0 = time.time()
        last = st.get("LastSwitch")
        jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": ["Films"], "Full": False})
        st = wait_switch(jf, last)
        report["switch_off_s"] = round(time.time() - t0, 1)
        report["after_off_status"] = {"Mode": st["Mode"], "LastSwitch": st["LastSwitch"], "Views": st["Views"], "ListenerPort": st["ListenerPort"]}
        report["basic_again"] = snapshot(jf, pid)
        report["v_exists_after_off"] = os.path.lexists(v)
        report["errors"] = [line for line in server.errors()][:20]
    finally:
        if not keep:
            server.stop()
        repo.stop()
    print(json.dumps(report, indent=1))


if __name__ == "__main__":
    main()
