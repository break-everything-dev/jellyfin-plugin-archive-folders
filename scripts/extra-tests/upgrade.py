#!/usr/bin/env python3
"""Updating from an older version in place: the same items, watch state and settings afterwards.

A server runs the old plugin with a Basic mode library, a Full mode library and the odd names of
hostile_names.py (whose items the old version stored with quotes in their paths, or shows with
escape codes). Every film is marked as played. Then the new plugin takes its place, as an update
from the catalogue does, and the server starts again.

usage: upgrade.py OLD_PLUGIN_DIR NEW_PLUGIN_DIR OUT.json
"""
import json
import os
import shutil
import sys
import tempfile
import time

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/mt-acc")
import lib  # noqa: E402

OLD, NEW, OUT = map(os.path.abspath, sys.argv[1:4])
os.chdir(tempfile.mkdtemp(prefix="af-upgrade-"))  # where the old version may write files named by an archive
lib.set_mode("Full")
ODD, BASIC, FULL = "/tmp/hn/zip/Movies", "/tmp/mf/a/Movies", "/tmp/mf/b/Movies"
CHECKS = {}


def check(name, ok, detail=None):
    CHECKS[name] = True if ok else f"FAIL: {detail}"
    print("ok  " if ok else "FAIL", name, "" if ok else detail, flush=True)


def films(jf):
    out = {}
    for lib_name, info in lib.libraries(jf).items():
        for i in jf.items(IncludeItemTypes="Movie", ParentId=info["ItemId"]):
            out[(lib_name, i["Name"])] = (i["Id"], i["UserData"]["Played"], i["Path"], len(i.get("MediaStreams") or []))
    return out


s = lib.Server("upgrade").fresh()
s.start(OLD)
jf = s.jf
for name, path in (("Odd", ODD), ("Basic", BASIC), ("Full", FULL)):
    jf.add_library(name, "movies", [path])
jf.scan()
lib.wait_idle(s)
jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": ["Full"], "Full": True, "InPlace": False})
while not lib.status(jf)["LastSwitch"] or lib.status(jf)["Switching"]:
    time.sleep(1)
lib.set_plugin_config(jf, MaxDepth=5, DownloadTweak=True)
jf.scan()
lib.wait_idle(s)
for i in jf.items(IncludeItemTypes="Movie"):
    jf.call("POST", f"/UserPlayedItems/{i['Id']}", query={"userId": jf.user_id})
before, config = films(jf), lib.plugin_config(jf)
unsafe = {k for k, v in before.items() if v[2].startswith("http") and any(c in v[2] for c in '"\\\n\t')}
print("stored with an unsafe path by the old version:", sorted(k[1] for k in unsafe))
s.stop()
target = os.path.join(s.dir, "data", "plugins", "ArchiveFolders")
shutil.rmtree(target)
shutil.copytree(NEW, target)
s.start()
time.sleep(40)  # the one-time check of stored items runs with the first periodic check
lib.wait_idle(s)
jf = s.jf
jf.scan()
lib.wait_idle(s)
after, now = films(jf), lib.plugin_config(jf)
check("the new version runs", lib.plugin(jf)["Status"] == "Active", lib.plugin(jf))
check("settings are kept", all(now[k] == v for k, v in config.items() if k != "PathFormat") and now["PathFormat"] == 1, {k: (config[k], now.get(k)) for k in config if config[k] != now.get(k)})
safe = {k: v for k, v in before.items() if k not in unsafe}
renamed = {k for k in safe if "%2" in k[1] or "%3F" in k[1]}
check("every other film is the same item, still played", all(after.get(k, (None,))[:3] == v[:3] for k, v in safe.items() if k not in renamed), {k: (v, after.get(k)) for k, v in safe.items() if after.get(k, (None,))[:3] != v[:3]})
ids = {v[0]: (k[1], v[1]) for k, v in after.items()}
check("titles with escape codes are real names now, same items, still played",
      sorted(ids.get(before[k][0], (None, None))[0] for k in renamed) == ["100% Real #1 What? (2007)", "It's %22 Literal (2008)"] and all(ids[before[k][0]][1] for k in renamed), [ids.get(before[k][0]) for k in renamed])
check("no unsafe path is left", not [v for v in after.values() if v[2].startswith("http") and any(c in v[2] for c in '"\\\n\t')])
check("the films that could not play before are there and probed", all(k in after and after[k][3] >= 3 for k in unsafe), {k: after.get(k) for k in unsafe})
check("no duplicates", len(after) == len(before), (len(before), len(after)))
check("Full mode library still in Full mode", {l["Name"]: l["Full"] for l in lib.status(jf)["Libraries"]} == {"Odd": False, "Basic": False, "Full": True})
jf.scan()
lib.wait_idle(s)
check("nothing changes at the next scan", films(jf) == after)
errors = s.errors(ignore=[r"plugin manifest: \"https://repo\.jellyfin\.org", "Probe Provider"])
check("no errors in the log", not errors, errors[:3])
s.stop()
with open(OUT, "w") as f:
    json.dump({"verdict": "PASS" if all(v is True for v in CHECKS.values()) else "FAIL", "checks": CHECKS}, f, indent=1)
sys.exit(not all(v is True for v in CHECKS.values()))
