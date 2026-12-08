"""Smoke test of Full mode across the plugin's lifecycle (ADR 0004 §2, §5, §7): restart, kill -9,
disable and enable, uninstall. After each step: where the library points, what stands at V
(mount, link or nothing), ids and watch state, and whether ordinary content is listed. Works on a
copy of the fixtures under /var/tmp. Prints one JSON report.

Usage: python3 scripts/experiments/full_lifecycle_smoke.py
"""
import json
import os
import shutil
import signal
import subprocess
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
import lib as L  # noqa: E402
from full_switch_smoke import X, WORK, movies, wait_switch  # noqa: E402


def at_v(v):
    with open("/proc/mounts") as f:
        if any(line.split()[1] == v for line in f):
            return "mounted"
    if os.path.islink(v):
        return "link -> " + os.readlink(v)
    return "folder" if os.path.isdir(v) else "nothing"


def state(server, v):
    jf = server.jf
    m = movies(jf)
    return {
        "locations": L.libraries(jf)["Films"]["Locations"],
        "at_v": at_v(v),
        "movies": len(m),
        "ids": {k: i["Id"] for k, i in sorted(m.items())},
        "played": sorted(k for k, i in m.items() if jf.call("GET", f"/Items/{i['Id']}", query={"userId": jf.user_id})["UserData"].get("Played")),
    }


def main():
    shutil.rmtree(WORK, ignore_errors=True)
    os.makedirs(X)
    shutil.copytree(os.path.join(L.FIX, "plain", "Movies"), os.path.join(X, "plain"))
    shutil.copytree(os.path.join(L.FIX, "archived", "zip-store", "Movies"), os.path.join(X, "zip"))
    subprocess.run(["chmod", "-R", "u+w", WORK], check=True)
    L.package("0.1.0.0")
    repo = L.Repo()
    repo.start()
    server = L.Server("smoke-life").fresh()
    r = {}
    try:
        server.start()
        L.install(server, "0.1.0.0")
        jf = server.jf
        jf.add_library("Films", "movies", [X])
        jf.scan()
        L.wait_idle(server)
        m = movies(jf)
        for k in ("plain/Loose Movie (2015).mkv", "zip/Sintel Test (2010)/Sintel Test (2010).mp4"):
            jf.call("POST", f"/UserPlayedItems/{m[k]['Id']}", query={"userId": jf.user_id})
        last = L.status(jf).get("LastSwitch")
        jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": ["Films"], "Full": True})
        st = wait_switch(jf, last)
        v = L.libraries(jf)["Films"]["Locations"][0]
        r["full"] = state(server, v)

        server.restart()
        L.wait_idle(server)
        r["after_restart"] = state(server, v)
        r["restart_same_ids"] = r["after_restart"]["ids"] == r["full"]["ids"]

        pid = server.pid
        os.kill(pid, signal.SIGKILL)
        t0 = time.time()
        while time.time() - t0 < 15 and at_v(v) == "mounted":
            time.sleep(0.25)
        r["after_kill"] = {"at_v": at_v(v), "seconds": round(time.time() - t0, 1),
                           "plain_reachable_at_v": os.path.exists(os.path.join(v, "plain", "Loose Movie (2015).mkv")),
                           "guard_left": subprocess.run(["pgrep", "-f", "archivefolders-guard"], capture_output=True, text=True).stdout.split()}
        server.start()
        L.wait_idle(server)
        r["after_kill_restart"] = state(server, v)
        r["kill_same_ids"] = r["after_kill_restart"]["ids"] == r["full"]["ids"]

        p = L.plugin(jf)
        jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Disable")
        t0 = time.time()
        while time.time() - t0 < 120 and L.libraries(jf)["Films"]["Locations"][0] == v:
            time.sleep(2)
        L.wait_idle(server)
        r["disable_noticed_s"] = round(time.time() - t0, 1)
        r["after_disable"] = state(server, v)
        server.restart()
        L.wait_idle(server)
        r["disabled_restarted"] = state(server, v)

        p = L.plugin(server.jf)
        server.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Enable")
        server.restart()
        t0 = time.time()
        while time.time() - t0 < 300 and L.libraries(server.jf)["Films"]["Locations"][0] != v:
            time.sleep(2)
        L.wait_idle(server)
        r["enabled_again"] = state(server, v)
        r["enable_same_ids"] = r["enabled_again"]["ids"] == r["full"]["ids"]

        L.uninstall(server)
        L.wait_idle(server)
        r["after_uninstall"] = state(server, v)
        root = os.path.dirname(os.path.dirname(v))
        r["views_root_exists_after_uninstall"] = os.path.lexists(root)
        r["views_parent_exists_after_uninstall"] = os.path.lexists(os.path.dirname(root))
        r["errors"] = [line[:300] for line in server.errors() if "plugin manifest" not in line][:20]
    finally:
        server.stop()
        repo.stop()
    print(json.dumps(r, indent=1))


if __name__ == "__main__":
    main()
