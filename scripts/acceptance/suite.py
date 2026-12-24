"""Acceptance suite (spec section 3, T1-T20), once per mode (T16).

Basic mode runs here. Full mode needs FUSE in the sandbox; without it every Full-mode test is
reported "not run" with what it needs (T16), and the Full-mode filesystem layer is covered by unit
tests that drive the filesystem operations without a mount.

usage: python3 scripts/acceptance/suite.py [TEST ...]     (default: all)
env:   JF_FIXTURES (/tmp/jf-fixtures), ACC_WORK (/var/tmp/acc), ACC_OUT (artifacts/acceptance),
       T15_DIR (SharpCompress test archives), ACC_CONFIGS ("read-only writable")
"""
import base64
import errno
import glob
import hashlib
import html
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
from jf import AUTH as JF_AUTH  # noqa: E402
import dump  # noqa: E402
import lib as L  # noqa: E402
from lib import (FIX, KINDS, PLUGIN_GUID, ROOT, WORK, Repo, Results, Server, add_variant_libraries, stop_servers, du_mb,  # noqa: E402
                 find_media_copies, install, libraries, log, package, plugin, plugin_config, set_plugin_config,
                 status, uninstall, variants, wait_idle)

OUT = os.environ.get("ACC_OUT", os.path.join(ROOT, "artifacts", "acceptance"))
T15_DIR = os.environ.get("T15_DIR", "/tmp/t15/sharpcompress/tests/TestArchives/Archives")
VERSION = "0.1.0.0"
UPGRADE = "0.1.1.0"
# Errors the stock server logs in this sandbox with or without the plugin (no internet access).
SANDBOX_ERRORS = [r"plugin manifest: \"https://repo\.jellyfin\.org"]

RES = Results(OUT)
REPO = Repo()


def fuse_state():
    dev = os.path.exists("/dev/fuse")
    helper = shutil.which("fusermount3") or shutil.which("fusermount")
    return dev and helper is not None, f"/dev/fuse {'present' if dev else 'missing'}, fusermount3 {'found' if helper else 'not found'}"


def full_mode_not_run():
    """Reports every Full-mode test as not run when the host has no FUSE; True if so."""
    usable, why = fuse_state()
    if usable:
        return False
    need = (f"needs FUSE in the sandbox ({why}): run the container with --device /dev/fuse --cap-add SYS_ADMIN "
            "(or equivalent) and install fuse3, then re-run this suite")
    for t in [f"T{i}" for i in range(1, 21)]:
        RES.add("Full", t, "NOT RUN", need)
    return True


def parse_utc(text):
    """Parses the server's UTC timestamps (up to 7 fractional digits, optional Z)."""
    import datetime
    m = re.match(r"(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.(\d+))?", text)
    frac = (m.group(2) or "0")[:6].ljust(6, "0")
    return datetime.datetime.strptime(m.group(1), "%Y-%m-%dT%H:%M:%S") + datetime.timedelta(microseconds=int(frac))


# ---------------------------------------------------------------- T1
BUILD = {}
FIRST = {}


def t1():
    """Build, unit tests and package once (shared by both modes); install through the manifest per mode."""
    os.makedirs(OUT, exist_ok=True)
    if not BUILD:
        build = subprocess.run(["dotnet", "build", "Jellyfin.Plugin.ArchiveFolders.slnx", "-c", "Release", "-m:1", "--nologo"],
                               cwd=os.path.join(ROOT, "src"), capture_output=True, text=True)
        open(os.path.join(OUT, "build.log"), "w").write(build.stdout + build.stderr)
        unit = []
        # The unit tests include mounted tests (FUSE views): they run on the build host with FUSE
        # present, even in the Basic pass, which hides FUSE from the server under test (T16).
        hidden = L.fuse_hidden()
        L.hide_fuse(False)
        try:
            runs = [(proj, subprocess.run(["dotnet", "test", proj, "-c", "Release", "--no-build", "-m:1"], cwd=os.path.join(ROOT, "src"),
                                          capture_output=True, text=True))
                    for proj in sorted(p for p in os.listdir(os.path.join(ROOT, "src")) if p.endswith(".Tests"))]
        finally:
            L.hide_fuse(hidden)
        for proj, r in runs:
            open(os.path.join(OUT, f"unit-{proj}.log"), "w").write(r.stdout + r.stderr)
            line = next((l.strip() for l in r.stdout.splitlines()[::-1] if "Passed!" in l or "Failed!" in l), "no result")
            unit.append((proj, r.returncode, re.sub(r", Duration.*", "", line)))
        BUILD.update(rc=build.returncode, warnings=re.findall(r"(\d+) Warning\(s\)", build.stdout), unit=unit)
    warnings, unit = BUILD["warnings"], BUILD["unit"]
    try:
        zip_path = package(VERSION)
        manifest = json.load(open(os.path.join(ROOT, "dist", "manifest.json")))
    except (RuntimeError, OSError) as e:
        RES.add(L.MODE, "T1", "FAIL", f"packaging failed: {e}")
        return None
    REPO.start()
    main = Server("main").fresh()
    main.start()
    entry = install(main, VERSION)
    main.full = L.MODE == "Full"
    st = status(main.jf) if entry else None
    FIRST[L.MODE] = dict(st or {}, log=main.logtext())
    # Out of the box the plugin is in Basic mode in both runs (R7.1); Full mode is offered where
    # FUSE is usable (the Full run) and the administrator turns it on (full_on).
    ok = (BUILD["rc"] == 0 and warnings and warnings[-1] == "0" and all(rc == 0 for _, rc, _ in unit)
          and entry is not None and entry.get("Status") == "Active" and st and st.get("Mode") == "Basic"
          and st.get("FullAvailable") == (L.MODE == "Full"))
    detail = (f"build exit {BUILD['rc']}, warnings {warnings[-1] if warnings else '?'}; unit tests: "
              + "; ".join(f"{p}: {l}" for p, _, l in unit)
              + f"; package {os.path.basename(zip_path)}, manifest versions {[v['version'] for v in manifest[0]['versions']]}; "
              + f"installed through the manifest: {entry and entry.get('Status')}, mode out of the box {st and st.get('Mode')}, "
              + f"Full mode offered: {st and st.get('FullAvailable')}")
    RES.add(L.MODE, "T1", "PASS" if ok else "FAIL", detail)
    return main


# ---------------------------------------------------------------- T16 (Basic part)
def t16(main):
    """Mode choice, notice, forced Basic, the warning before a switch, and stickiness (R7.1, R7.2)."""
    st = status(main.jf)
    page = main.jf.call("GET", "/web/ConfigurationPage", query={"name": "Archive Folders"}, raw=True)[2].decode(errors="replace")
    warns_first = "re-created" in page and "confirm(" in page
    if L.MODE == "Basic":
        notice = "No usable FUSE" in main.logtext()
        set_plugin_config(main.jf, ForceBasicMode=True)
        main.restart()
        forced = status(main.jf)
        set_plugin_config(main.jf, ForceBasicMode=False)
        main.restart()
        back = status(main.jf)
        # Sticky: FUSE appearing later does not switch the mode by itself.
        L.hide_fuse(False)
        try:
            main.restart()
            fuse_later = status(main.jf)
        finally:
            L.hide_fuse(True)
        main.restart()
        ok = (st["Mode"] == "Basic" and "FUSE" in (st.get("Reason") or "") and notice and warns_first
              and forced["Mode"] == "Basic" and "forced" in (forced.get("Reason") or "").lower() and back["Mode"] == "Basic"
              and fuse_later["Mode"] == "Basic" and fuse_later.get("Pending") is None)
        RES.add(L.MODE, "T16", "PASS" if ok else "FAIL",
                f"FUSE unavailable (fusermount3 not installed): starts in {st['Mode']} with reason '{st.get('Reason')}', log notice {notice}; "
                f"forced: {forced['Mode']} ('{forced.get('Reason')}'); unforced again: {back['Mode']}; FUSE available later: "
                f"stays {fuse_later['Mode']} (sticky; pending switch: {fuse_later.get('Pending')}); settings page warns before a mode change: {warns_first}")
        return
    jf = main.jf
    st0 = FIRST.get("Full") or {}
    offered = st0.get("Mode") == "Basic" and st0.get("FullAvailable") is True and "Full mode is available" in (st0.get("Reason") or "")
    notice = "Full mode is available" in (st0.get("log") or "")
    full_libs = [l["Name"] for l in st.get("Libraries", []) if l.get("Full")]
    views_up = [v for v in st.get("Views", []) if v.get("State") == "up"]
    in_place_off = not plugin_config(jf).get("InPlaceFolders") and all(v["MountPoint"] != v["Source"] for v in views_up)
    # Forcing Basic mode switches every library back (the plugin's one switch without an administrator's
    # Full mode action, R7.3), and Full mode is then refused.
    set_plugin_config(jf, ForceBasicMode=True)
    deadline = time.time() + 3600
    while time.time() < deadline and (status(jf)["Mode"] != "Basic" or status(jf).get("Switching")):
        time.sleep(5)
    wait_idle(main)
    forced = status(jf)
    forced_mounts = mounts_of(main)
    try:
        jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": [], "Full": True})
        refused = False
    except urllib.error.HTTPError as e:
        refused = e.code == 400
    # Sticky: unforcing changes nothing by itself, across a restart too.
    set_plugin_config(jf, ForceBasicMode=False)
    main.restart()
    back = status(jf)
    full_on(main)
    again = status(jf)
    # FUSE made unavailable after Full mode was turned on: an error, never a silent switch; the
    # links keep ordinary content at the same paths. FUSE removed while the server is stopped
    # (removing it under a running server leaves dead mounts, which view_down measures).
    main.stop()
    L.hide_fuse(True)
    try:
        mark = main.log_mark()
        main.start()
        gone = status(jf)
        gone_mounts = mounts_of(main)
        gone_links = all(os.path.islink(loc) for l in gone.get("Libraries", []) for loc in l.get("Locations", []))
        gone_logged = "FUSE is not usable now" in main.logtext(mark) and "[ERR]" in main.logtext(mark)
    finally:
        main.stop()
        L.hide_fuse(False)
    main.start()
    wait_idle(main)
    final = status(jf)
    ok = (offered and notice and warns_first and len(full_libs) == len(st.get("Libraries", [])) > 0 and views_up and in_place_off
          and forced["Mode"] == "Basic" and not forced_mounts and refused
          and back["Mode"] == "Basic" and again["Mode"] == "Full"
          and gone["Mode"] == "Full" and "not usable" in (gone.get("Reason") or "") and gone_logged and not gone_mounts and gone_links
          and final["Mode"] == "Full" and len(mounts_of(main)) == len(views_up))
    RES.add(L.MODE, "T16", "PASS" if ok else "FAIL",
            f"FUSE available: out of the box {st0.get('Mode')} with Full mode offered ({st0.get('FullAvailable')}, reason '{st0.get('Reason')}', log notice {notice}); "
            f"administrator turned Full mode on: {len(full_libs)}/{len(st.get('Libraries', []))} libraries, {len(views_up)} views up, in place off by default {in_place_off}; "
            f"forcing Basic switched them back: {forced['Mode']} ('{forced.get('Reason')}'), views mounted {len(forced_mounts)}, Full mode refused while forced {refused}; "
            f"unforced + restart: stays {back['Mode']} (sticky), turned on again: {again['Mode']}; FUSE made unavailable: stays {gone['Mode']} with the error "
            f"'{gone.get('Reason')}' (logged as an error {gone_logged}, views mounted {len(gone_mounts)}, links at the view paths {gone_links}); "
            f"FUSE back: {final['Mode']}, views mounted {len(mounts_of(main))}; settings page warns before a switch: {warns_first}")


def mounts_of(server):
    """Mount points of this plugin's views in the mount table."""
    out = []
    for line in open("/proc/self/mountinfo"):
        f = line.split()
        if "-" in f and f[f.index("-") + 1] == "fuse.archivefolders":
            out.append(f[4].replace("\\040", " "))
    return out


# ---------------------------------------------------------------- T2 / T3
def setup_main_libraries(main):
    for v in ["plain"] + variants():
        add_variant_libraries(main.jf, v)
    t = time.time()
    scan(main)
    log(f"main scan {time.time() - t:.0f} s")


def scan(server):
    """A library scan. On a server in the Full mode run (server.full), the administrator then turns Full
    mode on for every library still in Basic mode, as R7.1 has it: libraries are added and scanned
    as usual, then switched."""
    server.jf.scan()
    wait_idle(server)
    if L.MODE == "Full" and getattr(server, "full", False):
        full_on(server)


def full_on(server, names=None, full=True, in_place=False):
    """The administrator's action on the settings page: Full mode on (or off) for the named libraries, or
    for every library not yet in that mode. Waits for the switch. Returns its outcome, or None
    when the plugin is not active (a lifecycle step with the plugin disabled or removed)."""
    jf = server.jf
    try:
        st = status(jf)
    except urllib.error.HTTPError:
        return None
    todo = names or [l["Name"] for l in st.get("Libraries", []) if bool(l.get("Full")) != full]
    if not todo:
        return ""
    last = st.get("LastSwitch")
    t = time.time()
    jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": todo, "Full": full, "InPlace": in_place})
    deadline = time.time() + 7200
    while time.time() < deadline:
        time.sleep(2)
        st = status(jf)
        if not st.get("Switching") and st.get("LastSwitch") != last:
            break
    else:
        raise TimeoutError("Full mode switch did not finish")
    wait_idle(server)
    outcome = st.get("LastSwitch") or ""
    log(f"Full mode {'on' if full else 'off'} for {len(todo)} libraries in {time.time() - t:.0f} s: {outcome[:200]}")
    if "failed" in outcome or "not switched" in outcome:
        raise RuntimeError("switch failed: " + outcome)
    return outcome


def t2(main, mode_label=None, only=None, label="T2"):
    bad = {}
    for v in only or variants():
        for kind, diffs in checks.t2_variant(main.jf, v).items():
            if diffs:
                bad[f"{kind} {v}"] = diffs[:5]
    count = len(only or variants())
    RES.add(mode_label or L.MODE, label, "FAIL" if bad else "PASS",
            f"{count} variants x Movies/Shows/Music compared with plain/: " + (("all equal (Basic-mode allowances only)" if L.MODE == "Basic" else "all equal (no allowances beyond T2)") if not bad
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
    json.dump(timings, open(os.path.join(OUT, f"{L.MODE}-{label}_timings.json"), "w"), indent=1)
    verdict = "PASS" if not problems and not misses else "FAIL"
    detail = (f"{len(timings)} variants: bytes at start/middle/end equal the originals and one transcode + one remux with "
              f"seek completed: {'yes' if not problems else 'NO: ' + '; '.join(f'{k}: {v[0]}' for k, v in list(problems.items())[:5])}; "
              f"timing targets: {'all met' if not misses else 'MISSED: ' + '; '.join(misses[:8])}")
    RES.add(L.MODE, label, verdict, detail, {"problems": problems, "timings": timings})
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
    scan(main)
    libs = libraries(jf)
    books = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs["Edge books"]["ItemId"], "Fields": "Path", "userId": jf.user_id})["Items"]
    jf.call("DELETE", "/Library/VirtualFolders", query={"name": "Edge books", "refreshLibrary": "false"})
    scan(main)
    jf.add_library("Edge", "movies", [os.path.join(FIX, "edge")])
    scan(main)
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
        len(collision) == 1 and not L.archive_item(collision[0].get("Path", ""), checks.views(jf)) and bool(re.search(r"WRN\].*Collision \(2001\)\.zip", text)))
    checks_["comic archive is still a Book"] = any(i["Type"] == "Book" and i.get("Path", "").endswith("Comic 001.cbz") for i in books)
    quoted = next((i for i in movies if i.get("Name", "").startswith("Quote (2001)")), None)
    streams = jf.call("GET", f"/Items/{quoted['Id']}", query={"userId": jf.user_id}).get("MediaStreams") if quoted else None
    checks_["quotes in a name: probed, and nothing in the name taken as an option"] = bool(streams) and not os.path.exists(
        os.path.join(os.readlink(f"/proc/{main.pid}/cwd"), "af-injected.txt"))
    checks_["unicode name"] = any("Фильм" in i["Name"] for i in movies)
    checks_["deep archive: nothing past the depth limit"] = not any("Deep" in i["Name"] and i.get("Path", "").count(".zip") > 9 for i in movies)
    checks_["bomb/deep wrote nothing to disk (data+cache growth < 5 MB)"] = after - before < 5
    checks_["scan completed without errors"] = not [l for l in text.splitlines() if "[ERR]" in l and not any(re.search(p, l) for p in SANDBOX_ERRORS)]
    failed = [k for k, v in checks_.items() if not v]
    RES.add(L.MODE, "T7", "FAIL" if failed else "PASS",
            ("all edge checks hold" if not failed else "failed: " + "; ".join(failed)) + f"; disk growth {after - before:.1f} MB",
            checks_)


# ---------------------------------------------------------------- T14
def nested_off_control():
    """plain/ with the contents of the inner archives taken out: what the nested variants hold directly."""
    root = os.path.join(WORK, "nested-off-control")
    wipe(root)
    copytree_w(os.path.join(FIX, "plain"), root)
    # The fixtures are read-only; the control is a scratch copy that must be trimmed.
    r = L.real(root)
    subprocess.run(["chmod", "-R", "u+w", r], check=True)
    os.remove(os.path.join(r, "Movies", "Big Buck Test (2008)", "Big Buck Test (2008).mkv"))
    shutil.rmtree(os.path.join(r, "Shows", "Test Show (2020)", "Season 01"))
    shutil.rmtree(os.path.join(r, "Music", "Test Artist", "Test Album (2021)"))
    return root


def t14(main):
    jf = main.jf
    nested = [v for v in variants() if v.startswith("nested-")]
    control = nested_off_control()
    set_plugin_config(jf, NestedArchives=False)
    add_variant_libraries(jf, "nested-off-control", root=control)
    scan(main)
    libs = libraries(jf)
    bad = {}
    for v in nested:
        for kind, _ in KINDS:
            if not os.path.isdir(os.path.join(FIX, "archived", v, kind)):
                continue
            ctrl = dump.library_dump(jf, libs[f"{kind} nested-off-control"]["ItemId"], checks.location(libs[f"{kind} nested-off-control"]))
            ctrl = dump.restrict(ctrl, dump.expected_top_names(L.real(os.path.join(FIX, "archived", v, kind))))
            diffs = dump.compare(ctrl, dump.library_dump(jf, libs[f"{kind} {v}"]["ItemId"]), basic_mode=L.MODE == "Basic")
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
    scan(main)
    restored = t2(main, only=nested, label="T14-restore")
    RES.rows = [r for r in RES.rows if r["test"] != "T14-restore"]
    ok = not bad and not playback and restored
    RES.add(L.MODE, "T14", "PASS" if ok else "FAIL",
            f"nested off: {len(nested)} nested variants equal the control without inner archives: {not bad}"
            + (f" ({'; '.join(f'{k}: {v[0]}' for k, v in list(bad.items())[:4])})" if bad else "")
            + f"; direct contents play: {not playback}; on again + scan restores full T2: {restored}", {"diffs": bad, "playback": playback})


# ---------------------------------------------------------------- T17
FEATURE_FIELDS = {
    "Music artist and album folders": None, "Episode numbers": None, "Audio tags": None,
    "External subtitles and audio": None, "Embedded images and screen grabs": None,
    "Local artwork": None, "NFO metadata": None, "Trickplay": None, "Memory return after bursts": None,
}


def faults(main, features):
    """T17 without a switch in the plugin (T22): restarts the main server with the harness's
    startup hook (scripts/acceptance/faulthook) making the named mirrored features throw, or with
    no hook when `features` is empty. Returns (ok, what the hook patched)."""
    hook_dir = os.path.join(WORK, "faulthook")
    hook = os.path.join(hook_dir, "FaultHook.dll")
    if features and not os.path.exists(hook):
        subprocess.run(["dotnet", "build", os.path.join(ROOT, "scripts", "acceptance", "faulthook"), "-m:1", "-c", "Release",
                        "-o", hook_dir, "-nologo", "-v", "q"], check=True, stdout=subprocess.DEVNULL,
                       env=dict(os.environ, NUGET_AUDIT="false"))
    report = os.path.join(hook_dir, "patched.txt")
    if os.path.exists(report):
        os.replace(report, report + ".previous")
    main.stop()
    for k in ("DOTNET_STARTUP_HOOKS", "AF_FAULT_FEATURES", "AF_FAULT_REPORT"):
        main.env.pop(k, None)
    if features:
        main.env.update(DOTNET_STARTUP_HOOKS=hook, AF_FAULT_FEATURES=";".join(features), AF_FAULT_REPORT=report)
    main.start()
    if not features:
        return True, []
    lines = open(report).read().splitlines() if os.path.exists(report) else []
    patched = {l.split("\t")[0] for l in lines if l.endswith("\tpatched")}
    bad = [l for l in lines if "FAILED" in l or "UNKNOWN" in l] + [f"{f}: nothing patched" for f in features if f not in patched]
    open(os.path.join(OUT, "t17-faults.txt"), "a").write("\n".join([f"# {features}", *lines, ""]))
    return not bad, (bad or lines)


OTHERS = ["tar", "7z-store"]


def t17(main):
    if L.MODE == "Full":
        return t17_full(main)
    jf = main.jf
    sample = "zip-store"
    lines = []
    ok_all = True
    def refresh_all():
        jf = main.jf  # a restart replaces the client (new token)
        for v in ["plain", sample, *OTHERS]:
            for kind, _ in KINDS:
                lib = libraries(jf).get(f"{kind} {v}")
                if lib:
                    jf.call("POST", f"/Items/{lib['ItemId']}/Refresh", query={
                        "Recursive": "true", "MetadataRefreshMode": "FullRefresh", "ImageRefreshMode": "FullRefresh",
                        "ReplaceAllMetadata": "true", "ReplaceAllImages": "true", "RegenerateTrickplay": "true"})
        scan(main)

    for n, feature in enumerate(FEATURE_FIELDS):
        if n:
            # Each feature starts from a clean, settled library: no fault and a full refresh, so
            # what the previous feature's failure changed (folders, then their totals) is undone first.
            faults(main, [])
            refresh_all()
        mark = main.log_mark()
        injected, patched = faults(main, [feature])
        jf = main.jf
        refresh_all()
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
        # Refreshes and image extraction can still be in flight: the settled state decides, read
        # again until two readings in a row agree (at most 6 more, 30 s apart).
        for _ in range(6):
            if not spread:
                break
            time.sleep(30)
            wait_idle(main)
            again = spread_now()
            if again == (own, spread):
                break
            own, spread = again
        ok = injected and state.get("State", "").lower().startswith("off") and warned and not problems and not spread
        ok_all &= ok
        lines.append(f"{feature}: injected={injected} ({patched if not injected else len(patched)} methods), off={state.get('State')}, warned={warned}, playback ok={not problems}, "
                     f"own effect {sum(len(d) for d in own.values())} differences, beyond it in {OTHERS}: {spread or 'none'}")
    # Leave everything as it was: no hook, a full refresh with all features on.
    faults(main, [])
    refresh_all()
    restored = t2(main, only=[sample, *OTHERS], label="T17-restore")
    RES.rows = [r for r in RES.rows if r["test"] != "T17-restore"]
    RES.add(L.MODE, "T17", "PASS" if ok_all and restored else "FAIL", "; ".join(lines) + f"; all on again restores T2: {restored}")


def view_down(main):
    """Full mode: what a scan does to items, watch state and playlists while the views are down
    (FUSE made unavailable, so the folders show the archives themselves), and whether everything
    comes back when the views are up again. A measurement; FAIL if anything
    the user made is lost."""
    jf = main.jf
    v = "zip-store"
    lib = libraries(jf)[f"Movies {v}"]
    films = [i for i in checks._items(jf, lib["ItemId"]) if i.get("Type") == "Movie"]
    if len(films) < 2:
        RES.add(L.MODE, "view-down", "FAIL", f"needs two films in Movies {v}, found {len(films)}")
        return
    a, b = films[0], films[1]
    jf.call("POST", f"/UserPlayedItems/{a['Id']}", query={"userId": jf.user_id})
    jf.call("POST", f"/UserFavoriteItems/{b['Id']}", query={"userId": jf.user_id})
    jf.call("POST", f"/UserItems/{b['Id']}/UserData", {"PlaybackPositionTicks": 123450000}, query={"userId": jf.user_id})
    pl = jf.call("POST", "/Playlists", {"Name": "View down", "Ids": [a["Id"], b["Id"]], "UserId": jf.user_id, "MediaType": "Video"})["Id"]

    def state():
        out = {}
        for it in checks._items(jf, lib["ItemId"], fields="Path,DateCreated"):
            if it.get("Type") == "Movie":
                u = it.get("UserData") or {}
                out[it["Path"]] = (it["Id"], it.get("DateCreated"), u.get("Played"), u.get("PlaybackPositionTicks"), u.get("IsFavorite"))
        return out

    def playlist():
        return sorted(i["Id"] for i in jf.call("GET", f"/Playlists/{pl}/Items", query={"userId": jf.user_id})["Items"])

    before, pl_before = state(), playlist()
    try:
        # (a) FUSE goes away under the running server: the shutdown cannot unmount (that needs
        # fusermount3), so the views stay behind dead (ENOTCONN) through the next start and scan.
        L.hide_fuse(True)
        main.restart()
        dead_mounts = len(mounts_of(main))
        scan(main)
        dead, pl_dead = state(), playlist()
        main.stop()
        # (b) No view at all: the folders show the archives themselves. The harness clears the
        # dead mounts as the administrator would (fusermount3 -u, no root), then starts without FUSE.
        L.hide_fuse(False)
        for m in mounts_of(main):
            subprocess.run(["fusermount3", "-u", "-z", m], check=False)
        L.hide_fuse(True)
        main.start()
        absent_mounts = len(mounts_of(main))
        mark_b = main.log_mark()
        scan(main)
        cancelled = "library scan cancelled" in main.logtext(mark_b)
        absent, pl_absent = state(), playlist()
        main.stop()
    finally:
        L.hide_fuse(False)
    main.start()
    scan(main)
    after, pl_after = state(), playlist()
    lost = [p for p in before if after.get(p) != before[p]]
    ok = not lost and pl_after == pl_before and absent_mounts == 0 and len(absent) == len(before) and len(pl_absent) == len(pl_before)
    RES.add(L.MODE, "view-down", "PASS" if ok else "FAIL",
            f"measured on Movies {v}, {len(before)} films, playlist of {len(pl_before)}. (a) FUSE removed under the running server: "
            f"the shutdown could not unmount, {dead_mounts} dead mounts at the next start; one scan kept {len(dead)} films and "
            f"{len(pl_dead)} playlist entries (listing fails, the server removes nothing). (b) No views ({absent_mounts} mounts): the plugin "
            f"cancelled the scan: {cancelled}; after it {len(absent)} films and {len(pl_absent)} playlist entries. Views up again and one scan: {len(after)} films, same item "
            f"ids, dates added, played, resume position and favourite: {not lost}; playlist back: {pl_after == pl_before}"
            + (f"; changed: {[(p, before[p], after.get(p)) for p in lost[:3]]}" if lost else ""),
            {"before": before, "dead": dead, "absent": absent, "after": after})
    jf.call("DELETE", f"/Items/{pl}")


def t17_full(main):
    """Full mode mirrors nothing: the server's own code does all of it. Every mirrored feature is
    made to fail at once; nothing may change and nothing may warn."""
    sample = "zip-store"
    mark = main.log_mark()
    injected, patched = faults(main, list(FEATURE_FIELDS))
    jf = main.jf
    for v in ["plain", sample, *OTHERS]:
        for kind, _ in KINDS:
            lib = libraries(jf).get(f"{kind} {v}")
            if lib:
                jf.call("POST", f"/Items/{lib['ItemId']}/Refresh", query={
                    "Recursive": "true", "MetadataRefreshMode": "FullRefresh", "ImageRefreshMode": "FullRefresh",
                    "ReplaceAllMetadata": "true", "ReplaceAllImages": "true", "RegenerateTrickplay": "true"})
    scan(main)
    time.sleep(30)
    wait_idle(main)
    st = status(jf)
    warned = "needs updating" in main.logtext(mark)
    off = [f["Name"] for f in st.get("Features", []) if f.get("State", "").lower().startswith("off")]
    problems, _ = checks.t3_variant(jf, sample)
    same = t2(main, only=[sample, *OTHERS], label="T17-full")
    RES.rows = [r for r in RES.rows if r["test"] != "T17-full"]
    faults(main, [])
    ok = injected and not warned and not problems and same
    RES.add(L.MODE, "T17", "PASS" if ok else "FAIL",
            f"Full mode: all {len(FEATURE_FIELDS)} mirrored features made to fail at once by the harness's startup hook "
            f"(injected: {injected}, {patched if not injected else len(patched)} methods), then a replace-all refresh: "
            f"'needs updating' warnings {warned}, features reported off {off or 'none'} (none run in Full mode), "
            f"{sample} plays: {not problems}, {sample} and {OTHERS} still equal plain/: {same}")


# ---------------------------------------------------------------- loopback listener (SPEC_QUESTIONS 3)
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


def _probe_as_server(main, item, url, token, port):
    """Restarts the main server with an ffmpeg folder whose ffprobe is listener_probe.c, has it
    probe one archive item, and returns what the listener told that ffprobe (a child of the server
    with the configured probe path, so an allowed peer). The server is then restarted with the real
    ffmpeg and the item probed again."""
    d = os.path.join(WORK, "listener-probe")
    wipe(d)
    os.makedirs(d)
    subprocess.run(["gcc", "-O2", "-Wall", "-o", os.path.join(d, "ffprobe"), os.path.join(ROOT, "scripts", "acceptance", "listener_probe.c")], check=True)
    real_ffmpeg = os.environ.get("FFMPEG", "/usr/lib/jellyfin-ffmpeg/ffmpeg")
    os.symlink(real_ffmpeg, os.path.join(d, "ffmpeg"))
    plain = next(os.path.join(dp, f) for dp, _, fs in os.walk(os.path.join(FIX, "plain", "Movies")) for f in fs if f.startswith("Sintel Test (2010).") and f.endswith((".mkv", ".mp4")))
    outside = os.path.join(WORK, "listener-outside")
    wipe(outside)
    os.makedirs(outside)
    copy = os.path.join(outside, "Sintel Test (2010).zip")
    shutil.copyfile(os.path.join(FIX, "archived", "zip-store", "Movies", "Sintel Test (2010).zip"), copy)
    key = base64.urlsafe_b64encode(copy.encode()).decode().rstrip("=")
    rest = url.split(f"/{token}/", 1)[1]
    inner = rest.split("/", 1)[1]
    result = os.path.join(d, "answers.txt")
    with open(os.path.join(d, "listener-probe.conf"), "w") as f:
        f.write(f"real={os.path.join(os.path.dirname(real_ffmpeg), 'ffprobe')}\nlocal={plain}\n"
                f"outside=/{token}/{key}/{inner}\nresult={result}\n")
    answers = {}
    try:
        main.stop()
        main.env["FFMPEG"] = os.path.join(d, "ffmpeg")
        main.start()
        main.jf.call("POST", f"/Items/{item['Id']}/Refresh", query={"metadataRefreshMode": "FullRefresh", "imageRefreshMode": "Default"})
        deadline = time.time() + 180
        while time.time() < deadline and "done=1" not in (open(result).read() if os.path.exists(result) else ""):
            time.sleep(1)
        if os.path.exists(result):
            answers = dict(l.split("=", 1) for l in open(result).read().split() if "=" in l)
        L.wait_idle(main)
    finally:
        main.stop()
        main.env.pop("FFMPEG", None)
        main.start()
        main.jf.call("POST", f"/Items/{item['Id']}/Refresh", query={"metadataRefreshMode": "FullRefresh", "imageRefreshMode": "Default"})
        L.wait_idle(main)
        wipe(outside)
    return answers


def listener(main):
    """Conditions for the loopback listener: 127.0.0.1 only, token required, GET/HEAD with
    ranges for entries of archives inside library folders only, token never logged by the plugin,
    a taken port is an error (no silent move). Stop on disable/uninstall is checked in lifecycle.
    Full mode runs no listener at all (R5.7 allows one in Basic mode only)."""
    jf = main.jf
    if L.MODE == "Full":
        cfg = plugin_config(jf)
        st = status(jf)
        port = cfg.get("LoopbackPort") or 0
        paths = [i.get("Path", "") for i in jf.call("GET", "/Items", query={"Recursive": "true", "Fields": "Path", "userId": jf.user_id})["Items"]]
        http = [p for p in paths if p.startswith("http")]
        listening = bool(port) and _tcp_open("127.0.0.1", port)
        ok = not listening and not st.get("ListenerPort") and not http
        RES.add(L.MODE, "R5.7-listener", "PASS" if ok else "FAIL",
                f"Full mode: no loopback listener (stored port {port or 'none'}, listening {listening}, status port {st.get('ListenerPort')}); "
                f"item paths that are URLs: {len(http)} of {len(paths)}")
        return
    cfg = plugin_config(jf)
    token, port = cfg["Token"], cfg["LoopbackPort"]
    lib = libraries(jf)["Movies zip-store"]
    item = next(i for i in jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie",
                                                          "Fields": "Path", "userId": jf.user_id})["Items"] if "Sintel" in i["Name"])
    url = item["Path"]
    checks_ = {}
    # R5.7 peer check: this harness is not Jellyfin or its ffmpeg/ffprobe, so the right token alone
    # gets it nothing. (Playback in T3 is ffmpeg, a child of the server, reading through it.)
    mark = main.log_mark()
    checks_["right token from a process that is not Jellyfin or its ffmpeg/ffprobe -> refused (403)"] = _http_status(url, headers={"Range": "bytes=0-15"}) == 403
    checks_["the refusal is logged"] = "refused a request to the archive listener" in main.logtext(mark)
    checks_["unknown-peer warning not logged (the peer was found)"] = "cannot tell which process" not in main.logtext(0)
    # Decided before the peer check, so they can be asked from here.
    rest = url.split(f"/{token}/", 1)[1]
    checks_["missing token -> refused (404)"] = _http_status(f"http://127.0.0.1:{port}/{rest}") == 404
    wrong = "%032x" % int.from_bytes(os.urandom(16), "big")
    checks_["wrong token -> refused (404)"] = _http_status(f"http://127.0.0.1:{port}/{wrong}/{rest}") == 404
    checks_["token of the wrong length -> refused (404)"] = _http_status(f"http://127.0.0.1:{port}/{token[:-1]}/{rest}") == 404
    checks_["POST -> 405"] = _http_status(url, "POST") == 405
    checks_["PUT -> 405"] = _http_status(url, "PUT") == 405
    # The rest needs an allowed peer: the server's own ffprobe, asked by the server to probe the
    # item (scripts/acceptance/listener_probe.c). No test hook in the plugin (round 5 finding 4).
    answers = _probe_as_server(main, item, url, token, port)
    jf = main.jf
    checks_["the server's own ffprobe: valid token, GET with a range -> 206"] = answers.get("range") == "206"
    checks_["the server's own ffprobe: valid token, HEAD -> 200"] = answers.get("head") == "200"
    checks_["the server's own ffprobe: POST -> 405"] = answers.get("post") == "405"
    checks_["the server's own ffprobe: wrong token -> 404"] = answers.get("wrong-token") == "404"
    checks_["the server's own ffprobe: archive outside the library folders -> 404"] = answers.get("outside") == "404"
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
    # Listening, and answering (this harness is refused by the peer check, which only a running
    # listener makes).
    checks_["port free again: listener runs, no error"] = not st.get("ListenerError") and st.get("ListenerPort") == port \
        and _http_status(url, headers={"Range": "bytes=0-15"}) == 403
    ok = all(checks_.values())
    RES.add(L.MODE, "R5.7-listener", "PASS" if ok else "FAIL",
            "; ".join(f"{k}: {'ok' if v else 'FAILED'}" for k, v in checks_.items())
            + f" | answers seen by the server's ffprobe: {answers}"
            + f" | server's own log lines containing the token (item paths, ffmpeg command lines; not the plugin's): {len(server_lines)}"
            + (f" | plugin lines: {plugin_lines[:2]}" if plugin_lines else ""))


# ---------------------------------------------------------------- artwork from archives (decision 4)
def artwork(main):
    """Images over 10 MB are skipped with a warning; "Use artwork found inside archives" off removes
    the copies at the next restart; on again brings the artwork back at the next refresh.
    Full mode: the server reads artwork inside archives itself, as in a folder; the plugin copies
    nothing."""
    jf = main.jf
    root = os.path.join(WORK, "artwork-test")
    wipe(root)
    stage = os.path.join(root, "stage")
    os.makedirs(stage)
    movies = os.path.join(root, "Movies")
    os.makedirs(movies)
    plain_movie = L.real(os.path.join(FIX, "plain", "Movies", "Sintel Test (2010)"))
    for f in os.listdir(plain_movie):
        if f.endswith((".mp4", ".mkv")):
            shutil.copyfile(os.path.join(plain_movie, f), os.path.join(stage, "Artwork Test (2001).mp4"))
    small = next(glob.iglob(os.path.join(L.real(os.path.join(FIX, "plain")), "**", "*.jpg"), recursive=True))
    shutil.copyfile(small, os.path.join(stage, "fanart.jpg"))
    with open(small, "rb") as f:
        head = f.read()
    with open(os.path.join(stage, "poster.jpg"), "wb") as f:
        f.write(head + os.urandom(11 * 1024 * 1024))
    subprocess.run(["zip", "-q", "-0", "-r", os.path.join(movies, "Artwork Test (2001).zip"), "."], cwd=stage, check=True)
    shutil.rmtree(stage)
    mark = main.log_mark()
    jf.add_library("Artwork test", "movies", [movies])
    scan(main)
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
    if L.MODE == "Full":
        # As for a folder: the server uses both images itself (the 10 MB rule is the plugin's own,
        # for its copies in Basic mode); nothing is copied, nothing is reported.
        none_copied = not copies() and not status(jf).get("ArtworkBytes")
        jf.call("DELETE", "/Library/VirtualFolders", query={"name": "Artwork test", "refreshLibrary": "false"})
        scan(main)
        wipe(root)
        ok = "Primary" in kinds and small_used and none_copied
        RES.add(L.MODE, "R5.4-artwork", "PASS" if ok else "FAIL",
                f"Full mode: the server reads poster.jpg and fanart.jpg inside the archive itself (images {kinds}); "
                f"artwork copied by the plugin: {'none' if none_copied else sizes}")
        return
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
    scan(main)
    wipe(root)
    ok = big_skipped and small_used and removed and back
    RES.add(L.MODE, "R5.4-artwork", "PASS" if ok else "FAIL",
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
    RES.add(L.MODE, "T18", "PASS" if ok else "FAIL",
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
    for dirpath, dirs, files in os.walk(L.real(root)):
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
            plain = dump.library_dump(jf, libs[a]["ItemId"], checks.location(libs[a]))
            plain = dump.restrict(plain, dump.expected_top_names(L.real(os.path.join(root, variant, kind))))
            diffs += [f"{kind}: {d}" for d in dump.compare(plain, dump.library_dump(jf, libs[b]["ItemId"]), basic_mode=L.MODE == "Basic")]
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
    scan(main)
    steps = []
    m = lambda *p: L.real(os.path.join(root, *p))  # noqa: E731
    # remove
    shutil.rmtree(m("plain", "Movies", "Sintel Test (2010)"))
    os.remove(m(variant, "Movies", "Sintel Test (2010).zip"))
    wait_monitor(main)
    steps.append(("remove", compare_live(jf, root, variant, "T9")))
    # add back
    copytree_w(os.path.join(FIX, "plain", "Movies", "Sintel Test (2010)"), m("plain", "Movies", "Sintel Test (2010)"))
    shutil.copy2(L.real(os.path.join(FIX, "archived", variant, "Movies", "Sintel Test (2010).zip")), m(variant, "Movies", "Sintel Test (2010).zip"))
    wait_monitor(main)
    steps.append(("add", compare_live(jf, root, variant, "T9")))
    # replace: the movie gets another subtitle file
    sub = m("plain", "Movies", "Sintel Test (2010)", "Sintel Test (2010).de.srt")
    shutil.copy2(L.real(os.path.join(FIX, "plain", "Movies", "Big Buck Test (2008)", "Big Buck Test (2008).en.srt")), sub)
    tmp = m("t9-stage")
    copytree_w(m("plain", "Movies", "Sintel Test (2010)"), tmp)
    subprocess.run(["zip", "-q", "-0", "-r", m(variant, "Movies", "Sintel Test (2010).new.zip"), "."], cwd=tmp, check=True)
    shutil.rmtree(tmp)
    os.replace(m(variant, "Movies", "Sintel Test (2010).new.zip"), m(variant, "Movies", "Sintel Test (2010).zip"))
    wait_monitor(main)
    steps.append(("replace", compare_live(jf, root, variant, "T9")))
    ok = all(not d for _, d in steps)
    RES.add(L.MODE, "T9", "PASS" if ok else "FAIL",
            "; ".join(f"{s}: {'same as the folder change' if not d else 'differs: ' + d[0]}" for s, d in steps))


def t19(main):
    jf = main.jf
    variant = "zip-store"
    root = live_tree("t19", variant)
    add_live(jf, root, variant, "T19")
    scan(main)
    m = lambda *p: L.real(os.path.join(root, *p))  # noqa: E731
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
    scan(main)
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
    RES.add(L.MODE, "T19", "PASS" if ok else "FAIL",
            "; ".join(f"{s}: items {'equal the folder result' if not d else 'differ: ' + d[0]}, watch state {'equal' if w else 'DIFFERS'}" for s, d, w in steps)
            + ("" if ok else f"; final watch state: {states}"))


# ---------------------------------------------------------------- T8
def t8(main):
    hidden = "SharpCompress.Compressors.LZMA.LzmaStream"
    main.stop()
    # The server runs from a copy whose SharpCompress lacks the type (no test hook in the plugin).
    main.env["JF_BIN"] = L.server_without_type(hidden)
    main.start()
    mark = main.log_mark()
    scan(main)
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
                shown += [f"{v}: {i['Name']}" for i in items if L.archive_item(i.get("Path", ""), checks.views(main.jf))]
    others = [v for v in variants() if v not in affected]
    t2_ok = t2(main, only=others, label="T8-T2")
    t3_ok = t3(main, only=others, label="T8-T3")
    RES.rows = [r for r in RES.rows if r["test"] not in ("T8-T2", "T8-T3")]
    main.stop()
    main.env.pop("JF_BIN")
    main.start()
    scan(main)
    ok = bool(off) and warned and not shown and t2_ok and t3_ok
    RES.add(L.MODE, "T8", "PASS" if ok else "FAIL",
            f"server copy whose SharpCompress lacks {hidden}: formats off {off}, warning in log and on the page {warned}, 7z archives shown {shown or 'none'}; "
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


def _added_paths(server, snap, ignore_server_buckets=True):
    """Differences from the snapshot. The empty folders the server itself leaves behind for any
    removed item (measured by bucket_control on a plain library without the plugin) are ignored
    (SPEC T6/T20 note, decision 2026-12-08); each one ignored is still counted and listed."""
    r = subprocess.run([sys.executable, os.path.join(ROOT, "scripts", "treeguard.py"), "verify", server.dir, snap, "--names-only",
                        "--ignore", "log/*", "--ignore", "stdout.log", "--ignore", "pid"], capture_output=True, text=True)
    if r.returncode == 0:
        return []
    lines = [l for l in (r.stdout + r.stderr).splitlines() if l.strip() and not l.startswith("treeguard:")]
    kept, ignored = [], []
    patterns = BUCKETS.get("patterns", []) if ignore_server_buckets else []
    for line in lines:
        parts = line.split(None, 1)
        rel = parts[1] if len(parts) == 2 else ""
        full = os.path.join(server.dir, rel)
        if (parts[0] == "ADDED" and os.path.isdir(full) and not os.path.islink(full) and not os.listdir(full)
                and any(re.fullmatch(p, rel) for p in patterns)):
            ignored.append(rel)
        else:
            kept.append(line.strip())
    LEFT_IGNORED.setdefault(server.name, set()).update(ignored)
    return kept[:15]


BUCKETS = {}
LEFT_IGNORED = {}


def bucket_pattern(rel):
    """A server-made folder name with its hex bucket segments generalised."""
    return "/".join("[0-9a-f]{2}" if re.fullmatch(r"[0-9a-f]{2}", seg) else re.escape(seg) for seg in rel.split("/"))


def bucket_control():
    """Measures, without the plugin, which empty folders the server leaves behind when items are
    removed: a plain library is scanned (trickplay included), the library is removed and scanned
    away. Once per mode; the result is a row of its own and feeds _added_paths."""
    if BUCKETS:
        return
    s = Server("bucket-control").fresh()
    s.start()
    s.stop()
    snap = snapshot(s, "bucket-control-before")
    s.start()
    add_variant_libraries(s.jf, "plain")
    s.jf.scan()
    wait_idle(s)
    run_task(s, "RefreshTrickplayImages")
    for name in list(libraries(s.jf)):
        s.jf.call("DELETE", "/Library/VirtualFolders", query={"name": name, "refreshLibrary": "true"})
    time.sleep(5)
    s.jf.scan()
    wait_idle(s)
    s.stop()
    r = subprocess.run([sys.executable, os.path.join(ROOT, "scripts", "treeguard.py"), "verify", s.dir, snap, "--names-only",
                        "--ignore", "log/*", "--ignore", "stdout.log", "--ignore", "pid"], capture_output=True, text=True)
    empty = []
    for line in (r.stdout + r.stderr).splitlines():
        parts = line.split(None, 1)
        if len(parts) == 2 and parts[0] == "ADDED":
            full = os.path.join(s.dir, parts[1])
            if os.path.isdir(full) and not os.listdir(full) and re.search(r"/[0-9a-f]{2}$", parts[1]):
                empty.append(parts[1])
    patterns = sorted({bucket_pattern(e) for e in empty})
    BUCKETS.update(patterns=patterns, examples=empty[:10], count=len(empty))
    RES.add(L.MODE, "T6-control", "PASS" if patterns else "FAIL",
            f"no plugin: a plain library scanned (with trickplay), removed and scanned away leaves {len(empty)} empty bucket folders "
            f"of {len(patterns)} kinds: {patterns}; examples {empty[:4]}. T6/T20 ignore exactly these (empty, same kind of path) and list how many they ignored",
            BUCKETS)


def db_archive_rows(server):
    import sqlite3
    db = os.path.join(server.dir, "data", "data", "jellyfin.db")
    if not os.path.isfile(db):
        raise FileNotFoundError(db)
    con = sqlite3.connect(f"file:{db}?mode=ro", uri=True)
    try:
        if L.MODE == "Basic":
            rows = con.execute("select count(*) from BaseItems where Path like 'http://127.0.0.1:%'").fetchone()[0]
        else:
            # Full mode: rows for paths inside archives, i.e. paths with no real file under them.
            # A view path counts through its real folder; one under the view root that no stored
            # view explains is a leftover of the plugin too.
            paths = [r[0] for r in con.execute("select Path from BaseItems where Path like '/%'")]
            vmap = views_map(server)
            root = views_root(server)
            rows = 0
            for p in paths:
                for v, x in vmap.items():
                    if p == v or p.startswith(v + "/"):
                        p = x + p[len(v):]
                        break
                if p == root or p.startswith(root + "/"):
                    rows += 1
                elif not p.startswith(server.dir) and L.archive_item(p):
                    rows += 1
        orphans = con.execute("select count(*) from BaseItems b where b.ParentId is not null and not exists "
                              "(select 1 from BaseItems p where p.Id = b.ParentId)").fetchone()[0]
        return rows, orphans
    finally:
        con.close()


def views_root(server):
    return os.path.join(server.dir, "data", "data", "archive-folders", "views")


def views_map(server):
    """Every view path of a server with its real folder: from the plugin's stored view names, and
    from the links at the view paths (which outlive the plugin's files)."""
    root = views_root(server)
    out = {}
    cfg = os.path.join(server.dir, "data", "plugins", "configurations", "Jellyfin.Plugin.ArchiveFolders.xml")
    if os.path.isfile(cfg):
        for m in re.finditer(r"<string>([0-9a-f]{12}/[^<\t]+)\t([^<]+)</string>", open(cfg).read()):
            out[os.path.join(root, html.unescape(m.group(1)))] = html.unescape(m.group(2))
    for link in glob.glob(os.path.join(L.real(root), "*", "*")):
        if os.path.islink(link):
            out[os.path.join(root, os.path.relpath(link, L.real(root)))] = os.readlink(link)
    return out


def plain_dump(server):
    libs = libraries(server.jf)
    return {k: dump.library_dump(server.jf, libs[f"{k} plain"]["ItemId"]) for k, _ in KINDS}


def plain_plays(server):
    problems = []
    mounted = checks.views(server.jf)
    for kind, _ in KINDS:
        lib = libraries(server.jf)[f"{kind} plain"]
        for i in server.jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "Fields": "Path", "userId": server.jf.user_id, "MediaTypes": "Video,Audio"})["Items"]:
            if i.get("IsFolder"):
                continue
            p, _ = checks.t3_item(server.jf, i, checks.real_path(i["Path"], mounted))
            problems += p
    return problems


def lifecycle():
    bucket_control()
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
    scan(life)
    # Trickplay for plain items is made in the background after a scan; let it finish before the
    # snapshot, so later trickplay of plain items is not mistaken for something the plugin added.
    run_task(life, "RefreshTrickplayImages")
    # A second scan settles the server: the library roots get their poster (the first item with
    # an image) only at a scan after the items have images. Shown without any plugin: a second
    # scan of this exact setup adds those two posters and nothing else (DECISIONS, 2026-12-07).
    scan(life)
    life.restart()
    dump_before = plain_dump(life)
    life.stop()
    snap = snapshot(life, "life-before")
    life.start()
    mark = life.log_mark()
    install(life, VERSION)
    scan(life)
    dump_installed = plain_dump(life)
    if L.MODE == "Full":
        # Out of the box the plugin is in Basic mode (T5 above); the administrator turns Full mode on.
        life.full = True
        full_on(life)
    play_ok = not checks.t3_variant(life.jf, "zip-store")[0]

    def at_views():
        """Library folders that are views (Full mode)."""
        root = views_root(life)
        return [loc for lib in libraries(life.jf).values() for loc in lib.get("Locations") or [] if loc.startswith(root + "/")]

    # T10: disable/enable. The listener (Basic) or the views (Full) must go on disable without
    # waiting for the restart.
    port = plugin_config(life.jf).get("LoopbackPort") or 0
    # Full mode: on disable the libraries go back to their real folders and the views go, while
    # plugin code still runs (R7.3); the next start does not load the plugin.
    served = (lambda: _tcp_open("127.0.0.1", port)) if L.MODE == "Basic" else (lambda: bool(mounts_of(life)) or bool(at_views()))  # noqa: E731
    listening_before = served()
    views_before = at_views()
    p = plugin(life.jf)
    life.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Disable")
    deadline = time.time() + (75 if L.MODE == "Basic" else 600)
    while time.time() < deadline and served():
        time.sleep(2)
    listener_off_on_disable = listening_before and not served()
    life.restart()
    if L.MODE == "Full":
        scan(life)
    rows_disabled, _ = db_archive_rows(life)
    L.wait_plugin_updates(life)
    life.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Enable")
    life.restart()
    resumed = None
    if L.MODE == "Full":
        # Enabling is the administrator's action: the libraries go back to their views (ADR 0004 §2).
        deadline = time.time() + 1800
        while time.time() < deadline and (sorted(at_views()) != sorted(views_before) or status(life.jf).get("Switching")):
            time.sleep(5)
        wait_idle(life)
        resumed = sorted(at_views()) == sorted(views_before)
    scan(life)
    enabled_ok = not any(checks.t2_variant(life.jf, "zip-store").values()) and resumed is not False
    # upgrade
    lib = libraries(life.jf)["Movies zip-store"]
    movie = next(i for i in life.jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie", "userId": life.jf.user_id})["Items"] if "Sintel" in i["Name"])
    life.jf.call("POST", f"/UserPlayedItems/{movie['Id']}", query={"userId": life.jf.user_id})
    package(UPGRADE)
    install(life, UPGRADE)
    up = plugin(life.jf)
    scan(life)
    after_up = life.jf.call("GET", f"/Items/{movie['Id']}", query={"userId": life.jf.user_id})
    upgrade_ok = up["Version"].startswith("0.1.1") and up["Status"] == "Active" and after_up["UserData"]["Played"] and not any(checks.t2_variant(life.jf, "zip-store").values())

    # Full mode: a crash of the server removes the views (crash guard); the next start mounts them
    # again before start-up completes, so before any scan.
    crash = None
    if L.MODE == "Full":
        before = mounts_of(life)
        view_paths = at_views()
        os.kill(life.pid, signal.SIGKILL)
        deadline = time.time() + 20
        while time.time() < deadline and mounts_of(life):
            time.sleep(1)
        after_crash = mounts_of(life)
        links_after_crash = bool(view_paths) and all(os.path.islink(L.real(v)) for v in view_paths)
        mark_c = life.log_mark()
        life.start()
        text = life.logtext(mark_c)
        mounted_at = [l[1:24] for l in text.splitlines() if "Full mode view of" in l and " mounted on " in l]
        started_at = [l[1:24] for l in text.splitlines() if "Startup complete" in l]
        crash = {"views before": len(before), "after kill -9": len(after_crash), "links at the view paths after kill -9": links_after_crash,
                 "after restart": len(mounts_of(life)),
                 "mounted before start-up completed": bool(mounted_at) and bool(started_at) and max(mounted_at) <= min(started_at)}

    # NFO temp folders left behind (a crash between copy and delete) are removed at start-up.
    temp_root = os.path.join(os.environ.get("TMPDIR", "/tmp"), "jellyfin")  # BaseApplicationPaths.TempDirectory
    leftover = os.path.join(temp_root, "archivefolders-nfo-leftover-test")
    os.makedirs(leftover, exist_ok=True)
    open(os.path.join(leftover, "movie.nfo"), "w").write("<movie/>")
    life.restart()
    nfo_temp_cleaned = not os.path.exists(leftover)
    artwork_before = [d for d in glob.glob(os.path.join(life.dir, "data", "metadata", "library", "*", "*", "archive-artwork"))]

    # T5/T6: uninstall through the API. The listener (Basic) or the views (Full) go at the request,
    # before the restart.
    port = plugin_config(life.jf).get("LoopbackPort") or 0
    listening_before = served()
    p = plugin(life.jf)
    life.jf.call("DELETE", f"/Plugins/{p['Id']}/{p['Version']}", timeout=3600)
    time.sleep(3)
    listener_off_on_uninstall = listening_before and not served()
    life.restart()
    views_left = os.path.lexists(L.real(views_root(life)))
    artwork_after = [d for d in glob.glob(os.path.join(life.dir, "data", "metadata", "library", "*", "*", "archive-artwork"))]
    if L.MODE == "Basic":
        RES.add(L.MODE, "R5.7-listener-lifecycle", "PASS" if listener_off_on_disable and listener_off_on_uninstall and nfo_temp_cleaned and artwork_before and not artwork_after else "FAIL",
                f"listener stops on disable (no restart): {listener_off_on_disable}; on uninstall: {listener_off_on_uninstall}; "
                f"leftover NFO temp folder removed at start-up: {nfo_temp_cleaned}; copied artwork folders before uninstall {len(artwork_before)}, after {len(artwork_after)}")
    else:
        ok = (listener_off_on_disable and resumed and listener_off_on_uninstall and not views_left and crash and crash["after kill -9"] == 0
              and crash["links at the view paths after kill -9"]
              and crash["after restart"] == crash["views before"] > 0 and crash["mounted before start-up completed"] and not artwork_after)
        RES.add(L.MODE, "R7.3-views-lifecycle", "PASS" if ok else "FAIL",
                f"on disable (no restart) {len(views_before)} libraries pointed back at their real folders and the views went: {listener_off_on_disable}; "
                f"enabled again: back on the same views {resumed}; on uninstall (at the request) libraries back and views gone: {listener_off_on_uninstall}, "
                f"views folder left after uninstall: {views_left}; server killed (kill -9): {crash}; artwork copied by the plugin: {len(artwork_after)} folders")
    scan(life)
    dump_after = plain_dump(life)
    added = added_paths(life, snap)
    rows, orphans = db_archive_rows(life)
    errors = life.errors(mark, SANDBOX_ERRORS)
    plain_ok = not plain_plays(life)
    tasks = [t["Name"] for t in life.jf.call("GET", "/ScheduledTasks") if "rchive" in t["Name"]]
    t5_ok = dump_before == dump_installed == dump_after
    RES.add(L.MODE, "T5", "PASS" if t5_ok else "FAIL",
            f"plain library dump before install == after install+scan: {dump_before == dump_installed}; == after uninstall: {dump_before == dump_after}")
    t6_api = not added and rows == 0 and orphans == 0 and not errors and plain_ok and not tasks and play_ok

    # reinstall after uninstall (T10), then manual delete (T6 second half, T20); in Full mode with
    # Full mode turned on again, so the plugin is deleted by hand from a server in Full mode.
    install(life, UPGRADE)
    scan(life)
    reinstall_ok = not any(checks.t2_variant(life.jf, "zip-store").values())
    RES.add(L.MODE, "T10", "PASS" if rows_disabled == 0 and enabled_ok and upgrade_ok and reinstall_ok else "FAIL",
            f"disable+restart removes archive items: {rows_disabled == 0} ({rows_disabled} left); enable+scan restores T2: {enabled_ok}; "
            f"upgrade {VERSION} -> {UPGRADE} through the manifest keeps items and watch state: {upgrade_ok}; reinstall after uninstall: {reinstall_ok}")

    life.stop()
    for d in os.listdir(os.path.join(life.dir, "data", "plugins")):
        if d.startswith("Archive Folders"):
            shutil.rmtree(os.path.join(life.dir, "data", "plugins", d))
    life.start()
    mark2 = life.log_mark()
    scan(life)
    starts_scans = not life.errors(mark2, SANDBOX_ERRORS)
    plays = not plain_plays(life)
    left_rows, left_orphans = db_archive_rows(life)
    if L.MODE == "Full":
        # R5.3, Full mode: whatever the plugin left disappears at the next start or scan, no remedy.
        # The library still points at the view path, where the link to the real folder keeps
        # ordinary content (R7.3); that link and the views folder are reported as added paths
        # (SPEC_QUESTIONS 8), not ignored.
        added_hand = added_paths(life, snap)
        RES.add(L.MODE, "T6", "PASS" if t6_api and starts_scans and plays and left_rows == 0 and left_orphans == 0 and not added_hand else "FAIL",
                f"uninstall through the API: added paths {added or 'none'}, archive rows {rows}, orphan rows {orphans}, log errors {len(errors)}, "
                f"plain plays {plain_ok}, leftover tasks {tasks or 'none'}; plugin folder deleted by hand: server starts and scans without errors "
                f"{starts_scans}, plain plays {plays}, after one scan archive rows {left_rows}, orphans {left_orphans}, added paths {added_hand or 'none'}; server-left empty bucket folders ignored (T6-control): {len(LEFT_IGNORED.get(life.name, ()))}"
                + (f"; errors: {errors[:2]}" if errors else ""))
        RES.add(L.MODE, "T20", "PASS" if starts_scans and plays and left_rows == 0 and left_orphans == 0 and not added_hand else "FAIL",
                f"Full mode (R5.3): after deleting the plugin folder by hand the server starts and scans ({starts_scans}) and plays plain content ({plays}); "
                f"the next scan removed every archive entry with no remedy: rows {left_rows}, orphans {left_orphans}, added paths {added_hand or 'none'}; server-left empty bucket folders ignored (T6-control): {len(LEFT_IGNORED.get(life.name, ()))}")
        life.stop()
        return
    # Remedy (R5.3, Basic mode): reinstall and uninstall from the Dashboard.
    install(life, UPGRADE)
    uninstall(life)
    scan(life)
    rows_after, orphans_after = db_archive_rows(life)
    added_after = added_paths(life, snap)
    RES.add(L.MODE, "T6", "PASS" if t6_api and starts_scans and plays and rows_after == 0 and not added_after else "FAIL",
            f"uninstall through the API: added paths {added or 'none'}, archive rows {rows}, orphan rows {orphans}, log errors {len(errors)}, "
            f"plain plays {plain_ok}, leftover tasks {tasks or 'none'}; plugin folder deleted by hand: server starts and scans without errors "
            f"{starts_scans}, plain plays {plays}, archive entries left {left_rows} (accepted Basic-mode exception R7.4.3), "
            f"after reinstall+uninstall: rows {rows_after}, added paths {added_after or 'none'}; server-left empty bucket folders ignored (T6-control): {len(LEFT_IGNORED.get(life.name, ()))}" + (f"; errors: {errors[:2]}" if errors else ""))
    RES.add(L.MODE, "T20", "PASS" if starts_scans and plays and rows_after == 0 and orphans_after == 0 and not added_after else "FAIL",
            f"after deleting the plugin folder by hand the server starts and scans ({starts_scans}) and plays plain content ({plays}); "
            f"{left_rows} archive entries remained; reinstall + uninstall from the Dashboard removed them: rows {rows_after}, orphans {orphans_after}, added paths {added_after or 'none'}; server-left empty bucket folders ignored (T6-control): {len(LEFT_IGNORED.get(life.name, ()))}")
    life.stop()


# ---------------------------------------------------------------- T21
T21_USER = "t21other"
PNG = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==")


def _as_other(*cmd):
    """Runs a command as another user of the machine (not the server's user)."""
    return subprocess.run(["sudo", "-u", T21_USER, *cmd], capture_output=True, text=True)


def _mounted(path):
    with open("/proc/self/mountinfo") as f:
        return any(line.split()[4].replace("\\040", " ") == path for line in f)


def t21():
    """Separate views (R7.3), Full mode, on a writable copy of the media: another user changes X
    while the server runs; view paths, ids, metadata, images and watch state survive a restart, a
    container restart and an upgrade; the view root holds only empty folders on disk; deleting an
    ordinary item and saving metadata and artwork next to media behave as in a plain control;
    archives cannot be deleted, renamed or moved through the view; switching on, off and
    uninstalling repoint the library; with the view down in each of the four ways ordinary content
    stays listed and playable; in place is off unless turned on."""
    root = os.path.join(WORK, "t21-media")  # not WORK/t21: that is the server's own folder
    # A previous run left files of the other user here; only root can remove those.
    subprocess.run(["sudo", "rm", "-rf", "--one-file-system", L.real(root)], check=True)
    x = os.path.join(root, "media", "Movies")
    c = os.path.join(root, "control", "Movies")
    shutil.copytree(L.real(os.path.join(FIX, "plain", "Movies")), os.path.join(x, "plain"))
    shutil.copytree(L.real(os.path.join(FIX, "archived", "zip-store", "Movies")), os.path.join(x, "zip"))
    shutil.copytree(L.real(os.path.join(FIX, "plain", "Movies")), c)
    subprocess.run(["chmod", "-R", "a+rwX", root], check=True)
    if subprocess.run(["id", T21_USER], capture_output=True).returncode:
        subprocess.run(["sudo", "useradd", "-M", "-s", "/usr/sbin/nologin", T21_USER], check=True)
    zips = {n: L.sha256(os.path.join(x, "zip", n)) for n in os.listdir(os.path.join(x, "zip")) if n.endswith(".zip")}
    r = {}
    s = Server("t21").fresh()
    s.start()
    install(s, VERSION)
    jf = s.jf
    opts = dict(EnableRealtimeMonitor=True, SaveLocalMetadata=True, MetadataSavers=["Nfo"])
    jf.add_library("Films", "movies", [x], **opts)
    jf.add_library("Control", "movies", [c], **opts)
    jf.scan()
    wait_idle(s)

    def films(name):
        lib = libraries(jf)[name]
        return {i["Path"]: i for i in jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie",
                                                                     "Fields": "Path,Overview,ProductionYear,DateCreated", "userId": jf.user_id})["Items"]}

    def rel(path, base):
        return path[len(base) + 1:] if path.startswith(base + "/") else path

    def plain_ok(name, base):
        """Ordinary films of a library listed and playable (bytes at start, middle and end)."""
        fs = {rel(p, base): i for p, i in films(name).items()}
        plain = {k: i for k, i in fs.items() if k.startswith("plain/")}
        problems = []
        for k, i in plain.items():
            problems += checks.t3_item(jf, i, os.path.join(x, k))[0]
        return len(plain), problems

    # In place is off by default; Full mode on for Films only (the administrator's choice per library).
    st = status(jf)
    r["in place off by default"] = not plugin_config(jf).get("InPlaceFolders") and not any(l.get("Full") for l in st["Libraries"])
    full_on(s, ["Films"])
    v = libraries(jf)["Films"]["Locations"][0]
    r["switched on"] = v.startswith(views_root(s) + "/") and _mounted(v) and not _mounted(x) and libraries(jf)["Control"]["Locations"] == [c]

    # Another user changes X while the server runs; X is not locked and the view and the library follow.
    ops = [_as_other("cp", os.path.join(c, "Loose Movie (2015).mkv"), os.path.join(x, "plain", "Added By Other (2021).mkv")),
           _as_other("mv", os.path.join(x, "plain", "Loose Movie (2015).mkv"), os.path.join(x, "plain", "Renamed By Other (2016).mkv")),
           _as_other("rm", "-r", os.path.join(x, "plain", "Sintel Test (2010)"))]
    r["other user's changes succeeded (X not locked)"] = all(o.returncode == 0 for o in ops)
    def seen():
        return {"added": os.path.exists(os.path.join(v, "plain", "Added By Other (2021).mkv")),
                "renamed (new name)": os.path.exists(os.path.join(v, "plain", "Renamed By Other (2016).mkv")),
                "renamed (old name gone)": not os.path.exists(os.path.join(v, "plain", "Loose Movie (2015).mkv")),
                "removed (gone)": not os.path.exists(os.path.join(v, "plain", "Sintel Test (2010)"))}
    # The kernel keeps names and attributes it looked up through a FUSE mount for libfuse's
    # default 1 s; a name the server looked up just before can stay visible that long.
    at_once = seen()
    time.sleep(1.1)
    after_cache = seen()
    in_view = all(after_cache.values())
    r["changes in the view (after the kernel's 1 s cache)"] = in_view
    r["changes in the view, readings: right away; after 1.1 s"] = (at_once, after_cache)
    want = {"plain/Added By Other (2021).mkv", "plain/Renamed By Other (2016).mkv"}
    gone = {"plain/Loose Movie (2015).mkv", "plain/Sintel Test (2010)/Sintel Test (2010).mp4"}
    deadline = time.time() + 240
    while time.time() < deadline:
        names = {rel(p, v) for p in films("Films")}
        if want <= names and not (gone & names):
            break
        time.sleep(5)
    r["library followed without a scan"] = want <= names and not (gone & names)
    wait_idle(s)

    # Persistence: restart, container restart, plugin upgrade.
    fs = films("Films")
    for k in ("plain/Big Buck Test (2008)/Big Buck Test (2008).mkv", "zip/Sintel Test (2010)/Sintel Test (2010).mp4"):
        jf.call("POST", f"/UserPlayedItems/{fs[os.path.join(v, k)]['Id']}", query={"userId": jf.user_id})

    def persisted():
        out = {}
        for p, i in sorted(films("Films").items()):
            full = jf.call("GET", f"/Items/{i['Id']}", query={"userId": jf.user_id})
            out[p] = (i["Id"], i["Name"], i.get("ProductionYear"), i.get("Overview"), i.get("DateCreated"),
                      sorted((full.get("ImageTags") or {}).items()), full["UserData"].get("Played"))
        return {"view": libraries(jf)["Films"]["Locations"], "items": out}

    base = persisted()
    s.restart()
    wait_idle(s)
    after_restart = persisted()
    os.kill(s.pid, signal.SIGKILL)
    subprocess.run(["pkill", "-KILL", "-f", "archivefolders-guard"], check=False)
    subprocess.run(["fusermount3", "-u", "-z", v], capture_output=True)
    s.start()
    wait_idle(s)
    after_container = persisted()
    package(UPGRADE)
    install(s, UPGRADE)
    wait_idle(s)
    after_upgrade = persisted()
    r["same after restart"] = after_restart == base
    r["same after container restart"] = after_container == base
    r["same after upgrade"] = after_upgrade == base and plugin(jf)["Version"].startswith("0.1.1")

    # The view root on disk: only empty folders (and their parents), no files.
    found = subprocess.run(["find", L.real(views_root(s)), "-xdev", "-printf", "%y %s %P\\n"], capture_output=True, text=True).stdout.split("\n")
    found = [f for f in found if f]
    files = [f for f in found if not f.startswith("d ")]
    leaves = [f for f in found if f.startswith("d ") and f.count("/") == 1]
    r["view root holds only empty folders"] = not files and leaves and all(not os.listdir(os.path.join(L.real(views_root(s)), f.split(" ", 2)[2])) for f in leaves)
    r["view root on disk"] = found

    # Deleting an ordinary item, saving metadata and artwork next to media: as in the control.
    def delete(name, path):
        item = films(name).get(path)
        if item is None:
            return "item not in the library", os.path.exists(L.real(path) if not path.startswith(v) else os.path.join(x, rel(path, v)))
        try:
            jf.call("DELETE", f"/Items/{item['Id']}")
            code = 204
        except urllib.error.HTTPError as e:
            code = e.code
        return code, os.path.exists(L.real(path) if not path.startswith(v) else os.path.join(x, rel(path, v)))

    del_view = delete("Films", os.path.join(v, "plain", "Renamed By Other (2016).mkv"))
    del_ctrl = delete("Control", os.path.join(c, "Loose Movie (2015).mkv"))
    r["delete ordinary item: view, control (status, file still there)"] = [del_view, del_ctrl]

    def save(name, path, folder):
        item = jf.call("GET", f"/Items/{films(name)[path]['Id']}", query={"userId": jf.user_id})
        item["Overview"] = "Saved by T21"
        jf.call("POST", f"/Items/{item['Id']}", item)
        req = urllib.request.Request(jf.base + f"/Items/{item['Id']}/Images/Primary", data=base64.b64encode(PNG), method="POST",
                                     headers={"Authorization": JF_AUTH + f', Token="{jf.token}"',
                                              "Content-Type": "image/png"})
        urllib.request.urlopen(req, timeout=60).read()
        time.sleep(5)
        return sorted(os.listdir(folder))

    saved_view = save("Films", os.path.join(v, "plain", "Big Buck Test (2008)", "Big Buck Test (2008).mkv"), os.path.join(x, "plain", "Big Buck Test (2008)"))
    saved_ctrl = save("Control", os.path.join(c, "Big Buck Test (2008)", "Big Buck Test (2008).mkv"), os.path.join(c, "Big Buck Test (2008)"))
    r["metadata and artwork saved next to media: view, control"] = [saved_view, saved_ctrl]
    r["delete and save behave as in the control"] = del_view == del_ctrl and saved_view == saved_ctrl and len(saved_view) > 2

    # Archives cannot be deleted, renamed or moved through the view.
    zip_film = os.path.join(v, "zip", "Big Buck Test (2008)", "Big Buck Test (2008).mkv")
    try:
        jf.call("DELETE", f"/Items/{films('Films')[zip_film]['Id']}")
        api_delete = 204
    except urllib.error.HTTPError as e:
        api_delete = e.code
    entry = os.path.join(v, "zip", "Sintel Test (2010)")

    def err(fn):
        try:
            fn()
            return "done"
        except OSError as e:
            return errno.errorcode.get(e.errno, str(e.errno))
    fs_ops = {"rename": err(lambda: os.rename(entry, entry + " renamed")),
              "move": err(lambda: os.rename(entry, os.path.join(v, "plain", "Sintel moved"))),
              "rmdir": err(lambda: os.rmdir(entry)),
              "unlink inside": err(lambda: os.remove(os.path.join(entry, os.listdir(entry)[0]))),
              "move folder holding archives": err(lambda: os.rename(os.path.join(v, "zip"), os.path.join(v, "zip moved")))}
    zips_after = {n: L.sha256(os.path.join(x, "zip", n)) for n in os.listdir(os.path.join(x, "zip")) if n.endswith(".zip")}
    r["archive delete through the server (status)"] = api_delete
    # The harness is not the server: since R7.3's caller check these are refused before the
    # archive rule is reached (EACCES). The archive rule itself, from the process that owns the
    # mount, is T22 (a).
    r["archive changes through the view (by the harness, not the server)"] = fs_ops
    r["archives unchanged"] = zips_after == zips and all(o != "done" for o in fs_ops.values())

    wait_idle(s)

    # Switching off and on again: repointed back to X, then the same V.
    full_on(s, ["Films"], full=False)
    r["switched off: library at X, view gone"] = libraries(jf)["Films"]["Locations"] == [x] and not os.path.lexists(L.real(v))
    full_on(s, ["Films"])
    r["switched on again: same view path"] = libraries(jf)["Films"]["Locations"] == [v]

    # The view down, four ways (R7.3): ordinary content stays listed and playable.
    down = {}
    s.stop()
    probe = os.path.join("plain", "Big Buck Test (2008)", "Big Buck Test (2008).mkv")
    down["before the plugin starts (server stopped): link at V, ordinary file readable"] = (
        os.path.islink(L.real(v)) and open(os.path.join(v, probe), "rb").read(65536) == open(os.path.join(x, probe), "rb").read(65536))
    s.start()
    wait_idle(s)
    os.kill(s.pid, signal.SIGKILL)
    deadline = time.time() + 15
    while time.time() < deadline and not os.path.islink(L.real(v)):
        time.sleep(0.5)
    link_after_crash = os.path.islink(L.real(v))
    L.hide_fuse(True)
    try:
        s.start()
        n, problems = plain_ok("Films", v)
        down["after a crash (link back; started without FUSE): ordinary films listed, playable"] = (link_after_crash, n, problems[:3])
        s.stop()
    finally:
        L.hide_fuse(False)
    s.start()
    wait_idle(s)
    p = plugin(jf)
    jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Disable")
    deadline = time.time() + 600
    while time.time() < deadline and libraries(jf)["Films"]["Locations"] != [x]:
        time.sleep(3)
    wait_idle(s)
    n1, pr1 = plain_ok("Films", x)
    s.restart()
    n2, pr2 = plain_ok("Films", x)
    down["on disable: repointed to X, ordinary films listed, playable (running, after restart)"] = (libraries(jf)["Films"]["Locations"] == [x], n1, pr1[:3], n2, pr2[:3])
    L.wait_plugin_updates(s)
    jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Enable")
    s.restart()
    deadline = time.time() + 900
    while time.time() < deadline and libraries(jf)["Films"]["Locations"] != [v]:
        time.sleep(5)
    wait_idle(s)
    r["enabled again: back on the view"] = libraries(jf)["Films"]["Locations"] == [v]

    # Uninstall: the library goes back to X, the views folder goes.
    p = plugin(jf)
    jf.call("DELETE", f"/Plugins/{p['Id']}/{p['Version']}", timeout=3600)
    s.restart()
    r["uninstalled: library at X, views folder gone"] = libraries(jf)["Films"]["Locations"] == [x] and not os.path.lexists(L.real(views_root(s)))

    # Deleted by hand while in Full mode: reinstall, Full mode on, stop, delete the plugin folder.
    install(s, UPGRADE)
    full_on(s, ["Films"])
    ids_before = {rel(pth, v): i["Id"] for pth, i in films("Films").items() if rel(pth, v).startswith("plain/")}
    s.stop()
    for d in os.listdir(os.path.join(s.dir, "data", "plugins")):
        if d.startswith("Archive Folders"):
            shutil.rmtree(os.path.join(s.dir, "data", "plugins", d))
    s.start()
    jf.scan()
    wait_idle(s)
    n, problems = plain_ok("Films", v)
    ids_after = {rel(pth, v): i["Id"] for pth, i in films("Films").items() if rel(pth, v).startswith("plain/")}
    down["plugin deleted by hand: link at V, ordinary films listed with the same ids, playable"] = (os.path.islink(L.real(v)), n, ids_after == ids_before, problems[:3])
    s.stop()
    r["view down"] = down
    down_ok = (down["before the plugin starts (server stopped): link at V, ordinary file readable"]
               and all(t[0] and t[1] > 0 and not t[2] for t in [down["after a crash (link back; started without FUSE): ordinary films listed, playable"]])
               and down["on disable: repointed to X, ordinary films listed, playable (running, after restart)"][0]
               and down["on disable: repointed to X, ordinary films listed, playable (running, after restart)"][1] > 0
               and not down["on disable: repointed to X, ordinary films listed, playable (running, after restart)"][2]
               and down["on disable: repointed to X, ordinary films listed, playable (running, after restart)"][3] > 0
               and not down["on disable: repointed to X, ordinary films listed, playable (running, after restart)"][4]
               and all(down["plugin deleted by hand: link at V, ordinary films listed with the same ids, playable"][i] for i in (0, 1, 2))
               and not down["plugin deleted by hand: link at V, ordinary films listed with the same ids, playable"][3])
    checks_ok = [k for k, val in r.items() if k not in ("view root on disk", "view down", "delete ordinary item: view, control (status, file still there)",
                                                         "metadata and artwork saved next to media: view, control", "archive delete through the server (status)",
                                                         "archive changes through the view (by the harness, not the server)",
                                                         "changes in the view, readings: right away; after 1.1 s") and val is not True]
    ok = not checks_ok and down_ok
    RES.add(L.MODE, "T21", "PASS" if ok else "FAIL",
            "; ".join(f"{k}: {val}" for k, val in r.items() if k != "view root on disk") + f"; view root on disk: {r['view root on disk']}"
            + (f"; FAILED: {checks_ok}" if checks_ok else "") + ("" if down_ok else "; FAILED: view down"), r)
    # The writable copy of the media is T21's own scratch data (files of the other user among them):
    # it goes now, so later tests (T13 looks for media copies on disk) do not find it.
    subprocess.run(["sudo", "rm", "-rf", "--one-file-system", L.real(root)], check=True)


# ---------------------------------------------------------------- T22
SWITCH_PATTERNS = [b"ARCHIVEFOLDERS_TEST", "ARCHIVEFOLDERS_TEST".encode("utf-16-le"), b"TestFail", "TestFail".encode("utf-16-le"),
                   b"AF_FAULT", "AF_FAULT".encode("utf-16-le")]


def _t22_binary(zip_path):
    """(a) and 'one build': the mounted tests run against the plugin DLLs taken from the package,
    in the test process that owns the mount; the packaged DLLs carry none of the known test-switch
    names. Returns (ok, detail)."""
    import zipfile
    bindir = os.path.join(ROOT, "src", "Jellyfin.Plugin.ArchiveFolders.Tests", "bin", "Release", "net10.0")
    ours = ("Jellyfin.Plugin.ArchiveFolders.dll", "ArchiveFolders.Core.dll")
    packaged = {}
    with zipfile.ZipFile(zip_path) as z:
        for n in ours:
            data = z.read(n)
            packaged[n] = hashlib.sha256(data).hexdigest()
            switches = [p for p in SWITCH_PATTERNS if p in data]
            if switches:
                return False, f"{n} in the package contains test-switch names {switches}"
            with open(os.path.join(bindir, n), "wb") as f:
                f.write(data)
    r = subprocess.run(["dotnet", "test", "Jellyfin.Plugin.ArchiveFolders.Tests", "-c", "Release", "--no-build", "-m:1",
                        "--filter", "FullyQualifiedName~ArchiveOwnedOpenTests"], cwd=os.path.join(ROOT, "src"), capture_output=True, text=True)
    open(os.path.join(OUT, "t22a-mounted-tests.log"), "w").write(r.stdout + r.stderr)
    line = next((l.strip() for l in r.stdout.splitlines()[::-1] if "Passed!" in l or "Failed!" in l), "no result")
    used = {n: L.sha256(os.path.join(bindir, n)) for n in ours}
    same = used == packaged
    ok = r.returncode == 0 and "Passed!" in line and same
    return ok, (f"mounted ArchiveOwnedOpenTests with the packaged DLLs ({re.sub(r', Duration.*', '', line)}), "
                f"DLLs tested = DLLs packaged: {same} (sha256 {packaged['Jellyfin.Plugin.ArchiveFolders.dll'][:12]}...); "
                f"no test-switch names in the packaged DLLs; seen failing first: docs/review5/finding1-before.txt, item1-additions-before.txt")


def _zip(path, entries):
    import zipfile
    with zipfile.ZipFile(path, "w", zipfile.ZIP_STORED) as z:
        for name, data in entries:
            z.writestr(name, data)


def _bare(name):
    return re.sub(r" \(\d{4}\)$", "", name or "")


def t22():
    """View safety (R7.3) through a real mount with the packaged build. Full mode: (a) archive-owned
    files cannot be opened for a change from the process that owns the mount; (b) a process of
    the server's user that is not the server or below it cannot open or change anything through
    a view, and rm -rf / cp -r of the views folder change and copy nothing, while the server deletes,
    saves artwork and plays through the same views; (c) links. Both modes: (d) names that differ
    only in case."""
    root = os.path.join(WORK, "t22-media")
    wipe(root)
    loose = os.path.join(FIX, "plain", "Movies", "Loose Movie (2015).mkv")
    bbb = os.path.join(FIX, "plain", "Movies", "Big Buck Test (2008)", "Big Buck Test (2008).mkv")
    film = open(L.real(loose), "rb").read()
    r = {}

    # (d) material, used in both modes: a folder with Folder.jpg and folder.jpg beside a film and an
    # archive, and an archive whose entries differ only in case.
    x = os.path.join(root, "media", "Movies")
    case = os.path.join(x, "Case (2002)")
    os.makedirs(case)
    shutil.copyfile(L.real(loose), os.path.join(case, "Case (2002).mkv"))
    open(os.path.join(case, "Folder.jpg"), "wb").write(PNG)
    open(os.path.join(case, "folder.jpg"), "wb").write(PNG + b"\0")
    _zip(os.path.join(x, "Case Packed (2003).zip"), [("Case Packed (2003).mkv", film), ("Poster.jpg", PNG), ("poster.jpg", PNG + b"\0")])

    s = Server("t22").fresh()
    s.start()
    install(s, VERSION)
    jf = s.jf
    jf.add_library("Films", "movies", [x])
    jf.scan()
    wait_idle(s)

    def items(name):
        lib = libraries(jf)[name]
        found = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib["ItemId"], "IncludeItemTypes": "Movie",
                                                "Fields": "Path,MediaSources,RunTimeTicks", "userId": jf.user_id})["Items"]
        for i in found:
            # The server keeps " (year)" in some names and not in others; compare without it.
            i["Name"] = _bare(i["Name"])
        return found

    def case_ok():
        found = {i["Name"]: i for i in items("Films")}
        problems = []
        for name in ("Case", "Case Packed"):
            if name not in found:
                problems.append(f"{name} not listed")
                continue
            problems += checks.t3_item(jf, found[name], loose)[0]
        return sorted(found), problems

    if L.MODE == "Basic":
        names, problems = case_ok()
        ok = not problems
        RES.add(L.MODE, "T22", "PASS" if ok else "FAIL",
                f"(d) only; (a)-(c) are Full mode. Folder.jpg + folder.jpg beside a film and an archive, archive entries "
                f"Poster.jpg + poster.jpg: films listed {names}, direct play problems {problems[:3] or 'none'}")
        s.stop()
        wipe(root)
        return

    # (a) and "one build".
    a_ok, r["(a) archive-owned opens, packaged binary"] = _t22_binary(os.path.join(ROOT, "dist", f"archive-folders_{VERSION}.zip"))

    # (d) in Full mode.
    full_on(s, ["Films"])
    wait_idle(s)
    names, problems = case_ok()
    r["(d) names differing only in case: listed, direct play problems"] = (names, problems[:3] or "none")
    d_ok = not problems and {"Case", "Case Packed"} <= set(names)

    # (c) links: relative and absolute, to files and folders, inside and outside X, a broken link
    # and an archive behind a link; the control holds real copies.
    links = os.path.join(root, "links", "Movies")
    outside = os.path.join(root, "outside")
    os.makedirs(os.path.join(links, "Real Folder (2007)"))
    os.makedirs(os.path.join(outside, "Out Folder (2005)"))
    os.makedirs(os.path.join(root, "links", "src", "Rel Folder (2006)"))
    shutil.copyfile(L.real(loose), os.path.join(links, "Real (2001).mkv"))
    shutil.copyfile(L.real(loose), os.path.join(links, "Real Folder (2007)", "Real Folder (2007).mkv"))
    shutil.copyfile(L.real(loose), os.path.join(outside, "Out (2004).mkv"))
    shutil.copyfile(L.real(loose), os.path.join(outside, "Out Folder (2005)", "Out Folder (2005).mkv"))
    shutil.copyfile(L.real(loose), os.path.join(root, "links", "src", "Rel Folder (2006)", "Rel Folder (2006).mkv"))
    _zip(os.path.join(outside, "Zip (2009).zip"), [("Zip (2009).mkv", film)])
    os.symlink("Real (2001).mkv", os.path.join(links, "Rel Link (2002).mkv"))
    os.symlink(os.path.join(links, "Real (2001).mkv"), os.path.join(links, "Abs Link (2003).mkv"))
    os.symlink(os.path.join(outside, "Out (2004).mkv"), os.path.join(links, "Out Link (2004).mkv"))
    os.symlink(os.path.join(outside, "Out Folder (2005)"), os.path.join(links, "Out Folder (2005)"))
    os.symlink(os.path.join("..", "src", "Rel Folder (2006)"), os.path.join(links, "Rel Folder (2006)"))
    os.symlink("Real Folder (2007)", os.path.join(links, "Twin Folder (2010)"))
    os.symlink("/nonexistent/af-t22", os.path.join(links, "Broken (2008).mkv"))
    os.symlink(os.path.join(outside, "Zip (2009).zip"), os.path.join(links, "Zip (2009).zip"))
    control = os.path.join(root, "control", "Movies")
    # Real copies of what each link resolves to (copytree's dangling check reads relative links
    # against the current directory, so it would drop them).
    os.makedirs(control)
    for name in os.listdir(links):
        src = os.path.realpath(os.path.join(links, name))
        if not os.path.exists(src):
            continue
        (shutil.copytree if os.path.isdir(src) else shutil.copyfile)(src, os.path.join(control, name))
    os.remove(os.path.join(control, "Zip (2009).zip"))
    os.makedirs(os.path.join(control, "Zip (2009)"))
    open(os.path.join(control, "Zip (2009)", "Zip (2009).mkv"), "wb").write(film)
    jf.add_library("Linked", "movies", [links])
    jf.add_library("LinkControl", "movies", [control])
    jf.scan()
    wait_idle(s)

    def shape(name):
        return sorted((i["Name"], i.get("ProductionYear")) for i in items(name))

    before = shape("Linked")
    rel_link = next((i for i in items("Linked") if i["Name"] == "Rel Link"), None)
    if rel_link is not None:
        jf.call("POST", f"/UserPlayedItems/{rel_link['Id']}", query={"userId": jf.user_id})
    full_on(s, ["Linked"])
    wait_idle(s)
    after = shape("Linked")
    lv = libraries(jf)["Linked"]["Locations"][0]
    played_after = next((i for i in jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libraries(jf)["Linked"]["ItemId"],
                                                                     "IncludeItemTypes": "Movie", "Filters": "IsPlayed", "userId": jf.user_id})["Items"]
                         if i["Name"] == "Rel Link"), None)
    ctrl = shape("LinkControl")
    c_problems = []
    for i in items("Linked"):
        c_problems += checks.t3_item(jf, i, loose)[0]
    linked_now = {i["Name"]: i for i in items("Linked")}
    for name in ("Out Link", "Out Folder"):
        i = linked_now.get(name)
        if i is None:
            c_problems.append(f"{name} not in the library: {sorted(linked_now)}")
            continue
        try:
            jf.call("DELETE", f"/Items/{i['Id']}")
        except urllib.error.HTTPError as e:
            c_problems.append(f"delete {i['Name']}: HTTP {e.code}")
    deleted = {"Out Link: link gone": not os.path.lexists(os.path.join(links, "Out Link (2004).mkv")),
               "Out Link: target kept": os.path.exists(os.path.join(outside, "Out (2004).mkv")),
               "Out Folder: link gone": not os.path.lexists(os.path.join(links, "Out Folder (2005)")),
               "Out Folder: target kept": os.path.exists(os.path.join(outside, "Out Folder (2005)", "Out Folder (2005).mkv"))}
    r["(c) links: in the view, control, before the switch"] = (after, ctrl, before)
    r["(c) played state carried over the switch"] = played_after is not None
    r["(c) direct play problems; delete of linked items"] = (c_problems[:3] or "none", deleted)
    c_ok = after == ctrl == before and played_after is not None and not c_problems and all(deleted.values()) and lv.startswith(views_root(s) + "/")

    # (b) another program of the server's user, while the server works through the same views.
    work = os.path.join(root, "work", "Movies")
    os.makedirs(os.path.join(work, "Big Buck Test (2008)"))
    shutil.copyfile(L.real(bbb), os.path.join(work, "Big Buck Test (2008)", "Big Buck Test (2008).mkv"))
    shutil.copyfile(L.real(loose), os.path.join(work, "Loose Movie (2015).mkv"))
    jf.add_library("Work", "movies", [work], SaveLocalMetadata=True)
    jf.scan()
    wait_idle(s)
    full_on(s, ["Work"])
    wait_idle(s)
    v = libraries(jf)["Films"]["Locations"][0]
    snap = os.path.join(root, "films-before.json")
    subprocess.run([sys.executable, TREEGUARD, "snapshot", x, snap], check=True, capture_output=True)

    def err(fn):
        try:
            fn()
            return "done"
        except OSError as e:
            return errno.errorcode.get(e.errno, str(e.errno))

    target = os.path.join(v, "Case (2002)", "Case (2002).mkv")
    outsider = {
        "list": err(lambda: os.listdir(v)),
        "stat": err(lambda: os.stat(target)),
        "open to read": err(lambda: open(target, "rb").read(16)),
        "open inside an archive": err(lambda: open(os.path.join(v, "Case Packed (2003)", "Case Packed (2003).mkv"), "rb").read(16)),
        "append": err(lambda: open(target, "ab").write(b"x")),
        "truncate": err(lambda: os.truncate(target, 0)),
        "create": err(lambda: open(os.path.join(v, "new.txt"), "wb").write(b"x")),
        "mkdir": err(lambda: os.mkdir(os.path.join(v, "NewDir"))),
        "rename": err(lambda: os.rename(target, target + ".moved")),
        "delete": err(lambda: os.remove(target)),
    }
    allowed = {"list", "stat"}
    refused_ok = all(outsider[k] == "done" for k in allowed) and all(outsider[k] != "done" for k in outsider if k not in allowed)
    r["(b) another program, one by one"] = outsider

    copy = os.path.join(root, "views-copy")
    vroot = views_root(s)
    sweep = [subprocess.Popen(["rm", "-rf", vroot], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL),
             subprocess.Popen(["cp", "-r", vroot, copy], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)]
    # Meanwhile the server deletes an ordinary item, saves artwork next to media, and plays.
    wv = libraries(jf)["Work"]["Locations"][0]
    wfilms = {i["Name"]: i for i in items("Work")}
    server_side = {}
    try:
        jf.call("DELETE", f"/Items/{wfilms['Loose Movie']['Id']}")
        server_side["delete"] = 204
    except urllib.error.HTTPError as e:
        server_side["delete"] = e.code
    server_side["deleted from X"] = not os.path.exists(os.path.join(work, "Loose Movie (2015).mkv"))
    bb = wfilms["Big Buck Test"]
    req = urllib.request.Request(jf.base + f"/Items/{bb['Id']}/Images/Primary", data=base64.b64encode(PNG), method="POST",
                                 headers={"Authorization": JF_AUTH + f', Token="{jf.token}"', "Content-Type": "image/png"})
    urllib.request.urlopen(req, timeout=60).read()
    time.sleep(5)
    server_side["artwork saved next to media"] = sorted(os.listdir(os.path.join(work, "Big Buck Test (2008)")))
    server_side["direct play problems"] = checks.t3_item(jf, bb, bbb)[0][:3] or "none"
    server_side["transcode"] = checks._session(jf, bb, {"container": "mkv", "videoCodec": "h264", "audioCodec": "aac", "static": "false"})
    for p in sweep:
        p.wait(timeout=600)
    verify = subprocess.run([sys.executable, TREEGUARD, "verify", x, snap], capture_output=True, text=True)
    copied = [os.path.join(dp, f) for dp, _, fs in os.walk(copy) for f in fs]
    # cp -r copies a link as a link (a view shows links as links, R7.3): only regular files hold
    # bytes taken from the views.
    copied_files = [f for f in copied if stat.S_ISREG(os.lstat(f).st_mode)]
    copied_bytes = sum(os.lstat(f).st_size for f in copied_files)
    copied_links = sorted(f"{os.path.relpath(f, copy)} -> {os.readlink(f)}" for f in copied if os.path.islink(f))
    r["(b) rm -rf and cp -r of the views folder: Films unchanged (treeguard), regular files copied, bytes, links copied as links"] = (
        verify.returncode == 0, len(copied_files), copied_bytes, copied_links)
    r["(b) the server meanwhile"] = server_side
    b_ok = (refused_ok and verify.returncode == 0 and copied_bytes == 0
            and server_side["delete"] in (200, 204) and server_side["deleted from X"]
            and any(n.lower().startswith(("poster", "folder", "big buck test (2008)-poster")) or n.endswith(".png") for n in server_side["artwork saved next to media"])
            and server_side["direct play problems"] == "none" and server_side["transcode"][0]
            and _mounted(v) and _mounted(wv))
    s.stop()
    ok = a_ok and b_ok and c_ok and d_ok
    RES.add(L.MODE, "T22", "PASS" if ok else "FAIL",
            f"(a) {a_ok}, (b) {b_ok}, (c) {c_ok}, (d) {d_ok}; " + "; ".join(f"{k}: {val}" for k, val in r.items()), r)
    wipe(root)


# ---------------------------------------------------------------- identity across a switch (round 5 item 5)
def identity():
    """Full mode, an extra row (round 5 item 5): what a user set on items survives switching a
    library to Full mode and back: played state, play count, rating, like, favourite, position,
    chosen audio and subtitle stream, and collection membership, for ordinary and archive films."""
    media = os.path.join(WORK, "identity-media")
    wipe(media)
    loose = L.real(os.path.join(FIX, "plain", "Movies", "Loose Movie (2015).mkv"))
    plain_dir = os.path.join(media, "Plain", "Streams (2011)")
    zipped_dir = os.path.join(media, "Zipped")
    os.makedirs(plain_dir)
    os.makedirs(zipped_dir)
    srt = os.path.join(media, "subs.srt")
    open(srt, "w").write("1\n00:00:00,000 --> 00:00:02,000\nHello\n")
    streams = os.path.join(plain_dir, "Streams (2011).mkv")
    # Two audio streams and a subtitle, so a chosen stream differs from the default one.
    subprocess.run(["/usr/lib/jellyfin-ffmpeg/ffmpeg", "-y", "-v", "error", "-i", loose, "-i", loose, "-i", srt, "-map", "0:v:0", "-map", "0:a:0",
                    "-map", "1:a:0", "-map", "2:0", "-c", "copy", "-c:s", "srt", streams], check=True)
    _zip(os.path.join(zipped_dir, "Streams Zip (2012).zip"), [("Streams Zip (2012).mkv", open(streams, "rb").read())])
    s = Server("identity").fresh()
    s.start()
    install(s, VERSION)
    jf = s.jf
    jf.add_library("Films", "movies", [os.path.join(FIX, "plain", "Movies"), os.path.join(FIX, "archived", "zip-store", "Movies"),
                                       os.path.join(media, "Plain"), zipped_dir])
    jf.scan()
    wait_idle(s)
    fields = ("Played", "PlayCount", "Rating", "Likes", "IsFavorite", "PlaybackPositionTicks")
    chosen = {"Streams": (2, 3), "Streams Zip": (2, 3)}

    def films():
        out = {}
        for i in jf.items(IncludeItemTypes="Movie", Fields="Path"):
            kind = "archive" if L.archive_item(i["Path"], checks.views(jf)) else "plain"
            i["Name"] = _bare(i["Name"])
            out[f"{i['Name']} ({kind})"] = i
        return out

    def state(pick):
        out = {}
        for key, i in pick.items():
            d = jf.call("GET", f"/Items/{i['Id']}", query={"userId": jf.user_id})["UserData"]
            row = {k: d.get(k) for k in fields}
            if i["Name"] in chosen:
                src = jf.call("POST", f"/Items/{i['Id']}/PlaybackInfo", {"UserId": jf.user_id}, query={"userId": jf.user_id})["MediaSources"][0]
                row["streams (audio, subtitle)"] = (src.get("DefaultAudioStreamIndex"), src.get("DefaultSubtitleStreamIndex"))
            out[key] = row
        members = {}
        for box in jf.call("GET", "/Items", query={"Recursive": "true", "IncludeItemTypes": "BoxSet", "userId": jf.user_id})["Items"]:
            kids = jf.call("GET", "/Items", query={"ParentId": box["Id"], "userId": jf.user_id, "Fields": "Path"})["Items"]
            members[box["Name"]] = sorted(f"{_bare(k['Name'])} ({'archive' if L.archive_item(k['Path'], checks.views(jf)) else 'plain'})" for k in kids)
        return {"items": out, "collections": members}

    all_films = films()
    keys = ["Big Buck Test (plain)", "Sintel Test (archive)", "Streams (plain)", "Streams Zip (archive)"]
    pick = {k: all_films[k] for k in keys if k in all_films}
    for n, i in enumerate(pick.values()):
        jf.call("POST", f"/UserItems/{i['Id']}/UserData", {
            "Played": True, "PlayCount": 3 + n, "Rating": 7.5 - n, "IsFavorite": n % 2 == 0,
            "PlaybackPositionTicks": 123450000 + n}, query={"userId": jf.user_id})
        if i["Name"] in chosen:
            audio, sub = chosen[i["Name"]]
            jf.call("POST", "/Sessions/Playing/Progress", {"ItemId": i["Id"], "MediaSourceId": i["Id"], "AudioStreamIndex": audio,
                                                           "SubtitleStreamIndex": sub, "PositionTicks": 123450000 + n, "PlaySessionId": f"identity-{n}"})
    jf.call("POST", "/Collections", query={"name": "Carried", "ids": ",".join(i["Id"] for i in pick.values())})
    wait_idle(s)
    before = state(pick)
    rows = {"films found": sorted(all_films), "before (real folders)": before}
    ok = len(pick) == len(keys) and len(before["collections"].get("Carried", [])) == len(keys) \
        and all(before["items"][k].get("streams (audio, subtitle)") == (2, 3) for k in keys if k.startswith("Streams"))
    for label, full in (("after Full mode on", True), ("after Full mode off again", False)):
        full_on(s, ["Films"], full=full)
        wait_idle(s)
        now = films()
        moved = {k: now[k] for k in pick if k in now}
        got = state(moved)
        rows[label] = got
        ids_changed = all(moved[k]["Id"] != pick[k]["Id"] for k in moved) if full else True
        ok = ok and len(moved) == len(pick) and got == before and ids_changed
        pick = moved
    s.stop()
    wipe(media)
    RES.add(L.MODE, "R7.3-identity", "PASS" if ok else "FAIL",
            "user data, chosen streams and collection membership of ordinary and archive films across Full mode on and off: "
            + "; ".join(f"{k}: {v}" for k, v in rows.items()), rows)

# ---------------------------------------------------------------- T11
def t11():
    """Method (decision 2026-12-07): one warm-up scan discarded, then five alternating pairs
    (without, with), medians compared; every sample is reported. In Full mode "with" means the
    library is in Full mode: it points at the plugin's view of the folder."""
    lib_root = os.path.join(WORK, "t11-library")
    # Each sample scans the films for the first time. In Full mode the administrator turns Full mode on
    # for the library first, so it must exist (empty) before the films arrive: both arms add the
    # library on an empty folder and move the same films in (a rename, instant) before the scan.
    films = lib_root + "-films"
    empty = lib_root + "-empty"
    if os.path.isdir(L.real(lib_root)) and not os.path.isdir(L.real(films)):
        os.rename(L.real(lib_root), L.real(films))
    if not os.path.isdir(L.real(films)):
        for i in range(120):
            d = L.real(os.path.join(films, f"Film {i:03d} (2000)"))
            os.makedirs(d)
            shutil.copy2(L.real(os.path.join(FIX, "plain", "Movies", "Loose Movie (2015).mkv")), os.path.join(d, f"Film {i:03d} (2000).mkv"))
    os.makedirs(L.real(empty), exist_ok=True)
    samples = []

    def one(label):
        s = Server("t11").fresh()
        s.start()
        if label == "with":
            install(s, VERSION)
        os.rename(L.real(empty), L.real(lib_root))
        try:
            s.jf.add_library("Films", "movies", [lib_root])
            if label == "with" and L.MODE == "Full":
                full_on(s)
            for name in os.listdir(L.real(films)):
                os.rename(os.path.join(L.real(films), name), os.path.join(L.real(lib_root), name))
            t = time.time()
            s.jf.scan()
            # The same end-of-scan test for both arms: signals only the plugin reports are left out.
            wait_idle(s, settle=3, plugin_signals=False)
            wall = time.time() - t
            # The scan's own duration as the server records it. The wall-clock figure includes the
            # harness's idle polling (1 s steps, 3 quiet polls), which moves a sample by ~2 s.
            task = next(x for x in s.jf.call("GET", "/ScheduledTasks", query={"isHidden": "false"}) if x.get("Key") == "RefreshLibrary")
            last = task["LastExecutionResult"]
            took = (parse_utc(last["EndTimeUtc"]) - parse_utc(last["StartTimeUtc"])).total_seconds()
        finally:
            s.stop()
            for name in os.listdir(L.real(lib_root)):
                os.rename(os.path.join(L.real(lib_root), name), os.path.join(L.real(films), name))
            os.rename(L.real(lib_root), L.real(empty))
        return took, wall

    warm, warm_wall = one("without")
    walls = []
    for _ in range(5):
        for label in ("without", "with"):
            took, wall = one(label)
            samples.append((label, round(took, 2)))
            walls.append((label, round(wall, 2)))
    import statistics
    without = [t for l, t in samples if l == "without"]
    with_ = [t for l, t in samples if l == "with"]
    a, b = statistics.median(without), statistics.median(with_)
    diff = (b - a) / a * 100
    RES.add(L.MODE, "T11", "PASS" if abs(diff) < 10 else "FAIL",
            f"archive-free library of 120 films, scan time as the server records it (Scan Media Library start to end); "
            f"warm-up {warm:.2f} s discarded, 5 alternating pairs: median {a:.2f} s without, "
            f"{b:.2f} s with the plugin: {diff:+.1f}%; samples without {without}, with {with_}; "
            f"wall clock to idle (harness polling included) without {[w for l, w in walls if l == 'without']}, "
            f"with {[w for l, w in walls if l == 'with']}",
            {"warm_up": warm, "warm_up_wall": warm_wall, "samples": samples, "wall_samples": walls})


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
    src = L.real(os.path.join(FIX, "plain", "Movies", "Loose Movie (2015).mkv"))
    size = 4 * 1024 ** 3 + 300 * 1024 ** 2
    big_tar(os.path.join(root, "huge", "Huge Movie (2020).tar"), src, size)
    for i in range(500):
        subprocess.run(["zip", "-q", "-0", "-j", os.path.join(root, "many", f"Small {i:03d} (2001).zip"), src], check=True)
    jf = main.jf
    mark = main.log_mark()
    jf.add_library("T12 huge", "movies", [os.path.join(root, "huge")])
    jf.add_library("T12 many", "movies", [os.path.join(root, "many")])
    scan(main)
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
    RES.add(L.MODE, "T12", "PASS" if ok else "FAIL",
            f"4.3 GiB stored tar entry: item {'present' if huge else 'MISSING'}, range reads at start / past 4 GiB / end {'equal' if not play else play} "
            f"(times {timing}); 500 small archives: {len(many)} items, log errors {len(errors)}")


# ---------------------------------------------------------------- T13
def t13_control(vs):
    """A plain-folder control of the same shape as the archive run (decision 2026-12-07):
    for every archive library 'Kind v', a library 'Kind ctrl-v' of plain/ folders holding the same
    items (plain copies: hard links would change the fixtures' link count and ctime, which T4
    checks)."""
    root = os.path.join(WORK, "t13-control")
    wipe(root)
    for v in vs:
        for kind, _ in KINDS:
            variant_dir = L.real(os.path.join(FIX, "archived", v, kind))
            if not os.path.isdir(variant_dir):
                continue
            names = dump.expected_top_names(variant_dir)
            dest = L.real(os.path.join(root, v, kind))
            os.makedirs(dest)
            src = L.real(os.path.join(FIX, "plain", kind))
            for name in sorted(os.listdir(src)):
                if name in names:
                    subprocess.run(["cp", "-r", "--no-preserve=mode", os.path.join(src, name), dest], check=True)
    return root


def t3_library(jf, name):
    """T3's reads for a plain-folder library: every media item at start/middle/end/back from its own
    file, plus one transcode and one remux of the first video."""
    lib = libraries(jf)[name]
    first = None
    # In Full mode the item's path is below its view, which serves the server only (R7.3): the
    # original is read from the real folder.
    mounted = checks.views(jf)
    for item in checks._items(jf, lib["ItemId"]):
        if item.get("MediaType") not in ("Video", "Audio") or item.get("IsFolder"):
            continue
        checks.t3_item(jf, item, checks.real_path(item["Path"], mounted))
        if first is None and item["MediaType"] == "Video":
            first = item
    if first:
        checks._session(jf, first, {"container": "mkv", "videoCodec": "h264", "audioCodec": "aac", "static": "false"})
        checks._session(jf, first, {"container": "mkv", "videoCodec": "copy", "audioCodec": "copy", "static": "false"})


def memory_breakdown(server):
    """Where the server's memory is at the end of a run (the cause breakdown T13 asks for)."""
    out = {}
    try:
        for line in open(f"/proc/{server.pid}/status"):
            if line.split(":")[0] in ("VmHWM", "VmRSS", "RssAnon", "RssFile", "RssShmem", "Threads"):
                out[line.split(":")[0]] = line.split(":")[1].strip()
    except OSError:
        pass
    try:
        st = status(server.jf)
        out["plugin decoder memory peak (MB)"] = round(st.get("MemoryPeakBytes", 0) / 1048576, 1)
        out["plugin decoder memory now (MB)"] = round(st.get("MemoryUsedBytes", 0) / 1048576, 1)
    except Exception:  # noqa: BLE001 - diagnostics only
        pass
    return out


def t13():
    """The suite's scan and playback on the compressed and nested variants vs a plain-folder control
    of the same shape (same number and kinds of libraries and items), default settings."""
    compressed = [v for v in variants() if checks.timing_class(v) in ("compressed", "nested-compressed", "nested-stored")]
    out = {}
    originals = [os.path.join(dp, f) for dp, _, fs in os.walk(L.real(os.path.join(FIX, "plain"))) for f in fs if f.endswith((".mkv", ".mp4", ".flac"))]
    control = t13_control(compressed)
    for label in ("plain control", "compressed+nested"):
        s = Server("t13").fresh()
        s.start()
        install(s, VERSION)
        s.full = L.MODE == "Full"
        if os.environ.get("ACC_T13_DISABLE"):
            # Measurement runs only (measure after each memory measure): a feature off.
            set_plugin_config(s.jf, DisabledFeatures=os.environ["ACC_T13_DISABLE"].split(","))
            log(f"T13 measurement run with features off: {os.environ['ACC_T13_DISABLE']}")
        base = {d: du_mb(os.path.join(s.dir, d)) for d in ("data", "cache")}
        tmp_before = du_mb("/tmp")
        for v in compressed:
            if label == "plain control":
                for kind, ct in KINDS:
                    if os.path.isdir(L.real(os.path.join(control, v, kind))):
                        s.jf.add_library(f"{kind} ctrl-{v}", ct, [os.path.join(control, v, kind)], **L.FEATURE_OPTIONS)
            else:
                add_variant_libraries(s.jf, v)
        libs_count = len(libraries(s.jf))
        scan(s)
        for v in compressed:
            if label == "plain control":
                for kind, _ in KINDS:
                    if f"{kind} ctrl-{v}" in libraries(s.jf):
                        t3_library(s.jf, f"{kind} ctrl-{v}")
            else:
                checks.t3_variant(s.jf, v)
        wait_idle(s)
        plugin_owned = du_mb(os.path.join(s.dir, "data", "plugins")) + sum(
            os.path.getsize(os.path.join(s.dir, "config", "plugins", "configurations", f)) / 1024 / 1024
            for f in os.listdir(os.path.join(s.dir, "config", "plugins", "configurations")) if "ArchiveFolders" in f) \
            if os.path.isdir(os.path.join(s.dir, "config", "plugins", "configurations")) else 0
        growth = sum(du_mb(os.path.join(s.dir, d)) - base[d] for d in base) + max(0.0, du_mb("/tmp") - tmp_before)
        copies = find_media_copies([s.dir, "/tmp", "/var/tmp"], originals, exclude=[FIX, os.path.join(WORK, "live"), os.path.join(WORK, "nested-off-control"),
                                                                              os.path.join(WORK, "t11-library"), os.path.join(WORK, "t12"), control])
        # Artwork copied from archives into item metadata folders (decision 4): reported
        # separately from the 50 MB bookkeeping cap; it is still part of the growth figure above.
        artwork = sum(os.path.getsize(os.path.join(d, f)) for d in glob.glob(os.path.join(s.dir, "data", "metadata", "library", "*", "*", "archive-artwork"))
                      for f in os.listdir(d))
        out[label] = {"libraries": libs_count, "growth_mb": round(growth, 1), "plugin_owned_mb": round(plugin_owned, 2), "peak_rss_mb": s.peak_rss_mb(),
                      "media_copies": copies[:5], "artwork_bytes": artwork, "status_artwork_bytes": status(s.jf).get("ArtworkBytes"),
                      "memory": memory_breakdown(s)}
        s.stop()
    c, p = out["compressed+nested"], out["plain control"]
    # Peak memory is a documented figure, not a criterion (SPEC T13, decision 2026-12-09): it
    # must be measured and reported with its causes, whatever it is.
    measured = c["peak_rss_mb"] is not None and p["peak_rss_mb"] is not None
    ok = (c["plugin_owned_mb"] < 50 and c["growth_mb"] - p["growth_mb"] <= 50 and not c["media_copies"] and measured)
    excess = f"{c['peak_rss_mb'] - p['peak_rss_mb']:+.0f} MB" if measured else "not measured"
    RES.add(L.MODE, "T13", "PASS" if ok else "FAIL",
            f"plugin-owned on disk {c['plugin_owned_mb']} MB (cap 50); data/cache/temp growth {c['growth_mb']} MB vs {p['growth_mb']} MB on the control "
            f"(allowed +50); extracted media copies found: {c['media_copies'] or 'none'}; "
            f"artwork copied from archives {c['artwork_bytes']:,} bytes (settings page reports {c['status_artwork_bytes']}; not part of the 50 MB bookkeeping cap); "
            f"peak memory (a reported figure, not a criterion): {c['peak_rss_mb'] or 0:.0f} MB vs {p['peak_rss_mb'] or 0:.0f} MB on a plain control "
            f"of the same shape ({p['libraries']} vs {c['libraries']} libraries), excess {excess}; "
            f"memory at the end, archive run: {c['memory']}; control: {p['memory']}", out)

# ---------------------------------------------------------------- T15
def t15(main):
    if not os.path.isdir(T15_DIR):
        RES.add(L.MODE, "T15", "FAIL", f"cannot run: third-party archives not found at {T15_DIR} (docs/TEST_DATA.md says how to fetch them)")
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
    for dirpath, _, files in os.walk(L.real(T15_DIR)):
        for name in sorted(files):
            src = os.path.join(dirpath, name)
            rel = os.path.relpath(dirpath, L.real(T15_DIR))
            dest = os.path.join(control, rel, re.sub(r"\.[^.]+$", "", name) + " (extracted)")
            os.makedirs(dest, exist_ok=True)
            subprocess.run(["7z", "x", "-y", "-pnone", f"-o{dest}", src], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
    mark = main.log_mark()
    main.jf.add_library("T15", None, [T15_DIR])
    main.jf.add_library("T15 control", None, [control])
    scan(main)
    probe_error = re.compile(r'Error in "([^"]+)" for "([^"]+)"')

    def key(line):
        m = probe_error.search(line)
        # Real files log their path, archive items their name: compare the lowercase stem.
        return (m.group(1), os.path.splitext(os.path.basename(m.group(2)))[0].lower()) if m else None

    all_errors = main.errors(mark, SANDBOX_ERRORS)
    # In Full mode both libraries are read through views: an error names the path below the view,
    # which is translated to the real folder before the two rules below are applied.
    mounted = checks.views(main.jf)

    def real_of(line):
        m = probe_error.search(line)
        return checks.real_path(m.group(2), mounted) if m else line

    def in_control_tree(line):
        return control in line or real_of(line).startswith(control + "/")

    in_control = {key(e) for e in all_errors if in_control_tree(e)}
    # Errors on real files in the collection (not archives) are the server's own business.
    errors = [e for e in all_errors
              if not in_control_tree(e) and not (key(e) and key(e) in in_control)
              and not (probe_error.search(e) and real_of(e).startswith(T15_DIR + "/") and not L.archive_item(real_of(e)))]
    ok = r.returncode == 0 and not errors
    RES.add(L.MODE, "T15", "PASS" if ok else "FAIL",
            f"archive library (shared by both modes) against the reference tools: {library_line}; plugin scan of the same "
            f"archives as a library: log errors on archive items not also logged for their extracted twins {len(errors)}"
            + (f" ({errors[0][:160]})" if errors else "")
            + f"; errors the server logs for the same content as plain files: {len(all_errors) - len(errors)}")


# ---------------------------------------------------------------- main
def copytree_w(src, dst):
    """Copies a fixture tree as a writable scratch copy (the fixtures themselves are read-only).
    Both sides go through the real files: a Full mode view would show archives as folders."""
    shutil.copytree(L.real(src), L.real(dst))
    subprocess.run(["chmod", "-R", "u+w", L.real(dst)], check=True)


def wipe(root):
    """Deletes a scratch tree, even one copied from the read-only fixtures (through the real files)."""
    root = L.real(root)
    if os.path.lexists(root):
        subprocess.run(["chmod", "-R", "u+w", root], check=True)
        shutil.rmtree(root)


ONLY = set(os.environ.get("ACC_ONLY", "").split())


def wanted(test):
    """Development trial runs only (ACC_ONLY): anything skipped is reported FAIL 'did not run'."""
    return not ONLY or test.__name__ in ONLY


def guarded(test, *args):
    """Runs one test; a crash is that test's FAIL (with the error), and the suite goes on."""
    if not wanted(test):
        return None
    name = "T" + test.__name__[1:] if re.fullmatch(r"t\d+", test.__name__) else {"listener": "R5.7-listener", "artwork": "R5.4-artwork"}.get(test.__name__, test.__name__)
    try:
        return test(*args)
    except Exception as ex:  # noqa: BLE001 - any crash is a failure of this test
        import traceback
        log(traceback.format_exc())
        stop_servers(keep=args[0] if args else None)
        RES.rows = [r for r in RES.rows if not (r["mode"] == L.MODE and r["test"] == name)]
        RES.add(L.MODE, name, "FAIL", f"the test crashed: {type(ex).__name__}: {ex}")
        return None


def battery_config():
    """The configuration that runs every main-server test: read-only media (R2.5), in both modes
    (separate views need no write access to the real folders). The writable configuration repeats
    T2 and T3; T21 makes its own writable copy for the pass-through tests."""
    return "read-only"


def main_block(config):
    """Everything that runs on the main server. Returns the main server."""
    battery = config == battery_config()
    main = t1() if battery else None
    if main is None:
        REPO.start()
        main = Server("main").fresh()
        main.start()
        install(main, VERSION)
        main.full = L.MODE == "Full"
    setup_main_libraries(main)
    if battery and wanted(t16):
        # After the libraries exist, so Full mode has views to show, force away and bring back.
        t16(main)
    if battery:
        # T17 last: its replace-all refreshes change items (plain included) that the others compare.
        tests = [t2, t3, listener, artwork, t7, t14, t18, t19, t9, t8, t12, t15]
        if L.MODE == "Full":
            tests.append(view_down)
        for test in tests + [t17]:
            guarded(test, main)
    else:
        # The same T2 and T3 with the media in the other configuration, as rows of their own.
        t2(main, label=f"T2-{config}")
        t3(main, label=f"T3-{config}")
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
        s.full = L.MODE == "Full"
        for v in variants():
            add_variant_libraries(s.jf, v)
        s.jf.add_library("Edge", "movies", [os.path.join(FIX, "edge")])
        scan(s)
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
    RES.add(L.MODE, "T4-untouched", "PASS" if good and not problems else "FAIL",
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
        RES.add(L.MODE, "T4-untouched", "FAIL", f"crashed: {ex}")
        return True  # nothing points at the fixtures having changed; the strict T4 still runs


def run(selected):
    modes = os.environ.get("ACC_MODES", "Basic Full").split()
    if ONLY or os.environ.get("ACC_VARIANTS"):
        log(f"PARTIAL TRIAL RUN (ACC_ONLY={sorted(ONLY)}, ACC_VARIANTS={os.environ.get('ACC_VARIANTS')}): not an official result")
    L.hide_fuse(False)  # a run stopped earlier may have left it hidden
    try:
        for mode in modes:
            L.set_mode(mode)
            L.hide_fuse(False)
            if mode == "Full":
                if full_mode_not_run():
                    continue
                L.ensure_realroot()
            # Basic mode is tested on a host without FUSE (T16), Full mode on one with it.
            L.hide_fuse(mode == "Basic")
            log(f"==================== {mode} mode ====================")
            run_mode()
    finally:
        L.hide_fuse(False)


def run_mode():
    configs = os.environ.get("ACC_CONFIGS", "read-only writable").split()
    t4_parts = []
    for tree in TREES:
        good, line = treeguard("verify", tree, os.path.join(FIX, "snapshots", f"{tree}.json"))
        if not good:
            raise SystemExit(f"fixtures do not match their snapshots before the run ({line}); fix that first")
    if (not ONLY or "t4_untouched" in ONLY) and not guarded_untouched():
        raise SystemExit("T4-untouched: the fixtures changed while the plugin read them untouched; stop and fix the cause")
    try:
        for config in configs:
            set_fixture_permissions(read_only=(config == "read-only"))
            take_config_snapshots(config)
            main = main_block(config)
            # The lifecycle, T11 and T13 servers use the same port: the main server must be down.
            main.stop()
            if config == battery_config():
                for test in [t for t in (lifecycle, t21, t22, identity, t11, t13) if wanted(t) and (t not in (t21, identity) or L.MODE == "Full")]:
                    try:
                        if test is not lifecycle:
                            # The lifecycle's upgrade replaced dist/ with the upgrade version.
                            package(VERSION)
                        test()
                    except Exception as ex:  # noqa: BLE001
                        import traceback
                        log(traceback.format_exc())
                        stop_servers()
                        RES.add(L.MODE, "T" + test.__name__[1:] if test is not lifecycle else "T5", "FAIL", f"crashed: {ex}")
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
    RES.add(L.MODE, "T4", "PASS" if ok else "FAIL", " | ".join(p[1] for p in t4_parts) or "did not run")
    # A test that could not run is a failure (spec section 3).
    done = {r["test"] for r in RES.rows if r["mode"] == L.MODE}
    for n in [*range(1, 22 if L.MODE == "Full" else 21), 22]:
        if f"T{n}" not in done:
            RES.add(L.MODE, f"T{n}", "FAIL", "did not run: the suite stopped before it (see run.log)")


def _terminated(signum, frame):
    # A stopped suite must still restore fixture permissions and stop its servers: turning the
    # signal into SystemExit runs every `finally` on the way out (a bare SIGTERM skips them).
    raise SystemExit(f"terminated by signal {signum}")


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, _terminated)
    signal.signal(signal.SIGHUP, _terminated)
    run(sys.argv[1:])
