#!/usr/bin/env python3
"""Settings the server must not act on, by the configuration API and by a hand-edited settings file.

A  the configuration API answers 400 to a bad views folder, port, limit or name, and keeps the
   settings in use; it also keeps the plugin's own records whatever the caller sends for them.
B  a settings file with a port above 65535: the server starts, the status says what is wrong, and a
   good port saved later works without a restart.
C  a settings file whose views folder is the parent of the library folders: the libraries stay what
   they are, scans run, Full mode is refused with the reason, and uninstalling removes no folder.
D  Full mode with a views folder of one's own, then uninstall: folders the plugin created go, a
   folder that was there before stays, and so does everything beside it.

usage: settings_checks.py OUT.json   (env AF_PLUGIN_DIR)
"""
import glob
import json
import os
import re
import shutil
import sys
import time
import urllib.error
import zipfile

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/mt-acc")
import lib  # noqa: E402

lib.set_mode("Full")
PLUGIN_DIR = os.environ.get("AF_PLUGIN_DIR", "/tmp/plugin")
BASE = "/tmp/sc"
FILMS = f"{BASE}/media/Films"
FILM = "/tmp/mf/a/Movies/Alpha Zip (2001).zip"
R = {}


def check(part, name, ok, detail=None):
    R.setdefault(part, {})[name] = True if ok else f"FAIL: {detail}"
    print("ok  " if ok else "FAIL", part, name, "" if ok else detail, flush=True)


def fresh(name):
    shutil.rmtree(BASE, ignore_errors=True)
    os.makedirs(FILMS)
    shutil.copy2(FILM, f"{FILMS}/Zip (2001).zip")
    os.makedirs(f"{FILMS}/Plain (2002)")
    with zipfile.ZipFile(FILM) as z, open(f"{FILMS}/Plain (2002)/Plain (2002).mov", "wb") as f:
        f.write(z.read(z.namelist()[0]))
    s = lib.Server(name).fresh()
    s.start(PLUGIN_DIR)
    s.jf.add_library("Films", "movies", [FILMS])
    s.jf.scan()
    lib.wait_idle(s)
    return s


def films(jf):
    return sorted(i["Name"] for i in jf.items(IncludeItemTypes="Movie"))


def post(jf, **changes):
    try:
        lib.set_plugin_config(jf, **changes)
        return 204
    except urllib.error.HTTPError as e:
        return e.code


def edit_file(s, element, value):
    """Changes the plugin's settings file while the server is stopped."""
    s.stop()
    path = glob.glob(os.path.join(s.dir, "data", "plugins", "configurations", "*ArchiveFolders.xml"))[0]
    text = open(path).read()
    text, n = re.subn(rf"<{element}>.*?</{element}>|<{element} />", f"<{element}>{value}</{element}>", text)
    assert n == 1, text
    with open(path, "w") as f:
        f.write(text)
    s.start()


def switch(s, full):
    last = lib.status(s.jf).get("LastSwitch")
    try:
        s.jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": ["Films"], "Full": full, "InPlace": False})
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode()
    for _ in range(300):
        time.sleep(1)
        st = lib.status(s.jf)
        if not st["Switching"] and st["LastSwitch"] != last:
            break
    lib.wait_idle(s)
    return 202, lib.status(s.jf)["LastSwitch"]


def uninstall(s):
    p = lib.plugin(s.jf)
    s.jf.call("DELETE", f"/Plugins/{p['Id']}/{p['Version']}")
    s.restart()


# A
s = fresh("settings-a")
before = lib.plugin_config(s.jf)
for changes in ({"ViewsRoot": "views"}, {"ViewsRoot": f"{BASE}/media"}, {"ViewsRoot": f"{FILMS}/views"}, {"ViewsRoot": "/proc/views"}, {"LoopbackPort": 70000},
                {"LoopbackPort": -1}, {"MaxDepth": 0}, {"MemoryCapMb": 1}, {"DisabledFormats": ["zipp"]}, {"DisabledFeatures": ["nothing"]}):
    code = post(s.jf, **changes)
    check("A", f"refused: {changes}", code == 400 and lib.plugin_config(s.jf) == before, code)
problems = s.jf.call("POST", "/ArchiveFolders/CheckSettings", dict(before, LoopbackPort=70000, ViewsRoot=f"{BASE}/media"))
check("A", "the check names every problem", len(problems) == 2 and "70000" in problems[0] and FILMS in problems[1], problems)
check("A", "the log gives the reason too", "must be a full path" in s.logtext())
check("A", "other settings are saved, the plugin's own records are kept",
      post(s.jf, MaxDepth=5, Token="x", FullModeViews=["a\tb"], PathFormat=0) == 204 and lib.plugin_config(s.jf) == dict(before, MaxDepth=5), lib.plugin_config(s.jf))
check("A", "the library is untouched", films(s.jf) == ["Plain (2002)", "Zip (2001)"], films(s.jf))

# B
edit_file(s, "LoopbackPort", "70000")
st = lib.status(s.jf)
check("B", "the server runs and the status says what is wrong", "between 1 and 65535; 70000 is not" in st["ListenerError"] and st["ListenerPort"] == 0, st["ListenerError"])
port = 41000 + os.getpid() % 9000
post(s.jf, LoopbackPort=port)
time.sleep(3)
lib.wait_idle(s)
item = next((i for i in s.jf.items(IncludeItemTypes="Movie") if i["Name"] == "Zip (2001)"), None)
code = s.jf.call("GET", f"/Videos/{item['Id']}/stream", query={"static": "true"}, raw=True)[0] if item else None
check("B", "a good port works without a restart", lib.status(s.jf)["ListenerPort"] == port and not lib.status(s.jf)["ListenerError"] and item and f":{port}/" in item["Path"] and code == 200, (item, code))

# C
edit_file(s, "ViewsRoot", f"{BASE}/media")
st = lib.status(s.jf)
check("C", "the library is in Basic mode, as before", [(l["Name"], l["Full"], l["Locations"]) for l in st["Libraries"]] == [("Films", False, [FILMS])], st["Libraries"])
mark = s.log_mark()
s.jf.scan()
lib.wait_idle(s)
check("C", "scans are not cancelled", "scan cancelled" not in s.logtext(mark) and films(s.jf) == ["Plain (2002)", "Zip (2001)"], films(s.jf))
code, said = switch(s, True)
check("C", "Full mode is refused with the reason", code == 400 and "contains the library folder" in said, (code, said))
uninstall(s)
check("C", "uninstalled: the library has its folder, and the folder its files", lib.libraries(s.jf)["Films"]["Locations"] == [FILMS]
      and sorted(os.listdir(FILMS)) == ["Plain (2002)", "Zip (2001).zip"] and os.listdir(f"{BASE}/media") == ["Films"], os.listdir(f"{BASE}/media"))
s.stop()

# D
for part, root, kept in (("D new folder", f"{BASE}/own/a/views", [f"{BASE}/own"]), ("D existing folder", f"{BASE}/own/views", [f"{BASE}/own/views"]), ("D default", "", [])):
    s = fresh("settings-d")
    for k in kept:
        os.makedirs(k)
    check(part, "saved", post(s.jf, ViewsRoot=root) == 204)
    code, said = switch(s, True)
    where = lib.libraries(s.jf)["Films"]["Locations"][0]
    root = root or os.path.join(s.dir, "data", "data", "archive-folders", "views")
    check(part, "Full mode works there", where.startswith(root + "/") and films(s.jf) == ["Plain (2002)", "Zip (2001)"], (said, where, films(s.jf)))
    check(part, "the views folder cannot change now", post(s.jf, ViewsRoot="/tmp/other-views") == 400)
    uninstall(s)
    left = [os.path.relpath(os.path.join(d, n), BASE) for d, dn, fn in os.walk(f"{BASE}/own") for n in dn + fn]
    check(part, "uninstalled: only what was there before is left", all(os.path.isdir(k) for k in kept) and left == [os.path.relpath(k, BASE) for k in kept if k != f"{BASE}/own"]
          and not os.path.exists(os.path.join(s.dir, "data", "data", "archive-folders")), left)
    check(part, "the library is on its real folder", lib.libraries(s.jf)["Films"]["Locations"] == [FILMS], lib.libraries(s.jf)["Films"]["Locations"])
    s.stop()

ok = all(v is True for part in R.values() for v in part.values())
with open(sys.argv[1], "w") as f:
    json.dump({"verdict": "PASS" if ok else "FAIL", "checks": R}, f, indent=1)
print("PASS" if ok else "FAIL")
sys.exit(not ok)
