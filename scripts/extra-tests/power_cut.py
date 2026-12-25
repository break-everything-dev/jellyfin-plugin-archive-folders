#!/usr/bin/env python3
"""The power goes out: at any moment, in anything the plugin does. The server must come back by itself.

The server's folders are on a disk image of their own (ext4 on a loop device). A power cut is the
file system shut down on the spot (EXT4_IOC_SHUTDOWN without a log flush, as xfstests does it): what
was not on the disk yet is lost. Then every process is killed, the crash guard included, and every
mount goes. The disk is mounted again (its journal is replayed) and the server is started, once, the
way a machine boots; nobody presses anything. A forced stop of a container is the same without the loss.

Two libraries: "Films" with two folders of ordinary films and archives, all played and marked as
favourites, and a playlist; "Ordinary" without archives. After the start every film must be there
exactly once, with its marks, and play its original bytes; the playlist whole; the folders right; the
plugin's records (token, views) kept; the archives unchanged.

usage: power_cut.py OUT.json [part ...]     needs root (loop device, file system shutdown)
parts: idle    Full mode at rest; then boots without FUSE, and before the drive with the films is there
       on off  Full mode being turned on, and off
       restart-on restart-off   the same, but the server is restarted in an orderly way in the middle
       inplace-on inplace-off   the same with the views in place
       scan    the first library scan in Basic mode
       scan-full restart-scan   a library scan in Full mode, cut off or ended by an orderly restart
       token   the secret token being replaced
       settings  settings being saved, over and over
       disable uninstall
       load-basic load-full   under load: twelve films played at once, three of them converted, and library
                              scans; then the power is cut, the server alone is killed (and started again
                              at once, as a service manager does), or it is restarted in an orderly way
env:   AF_PLUGIN_DIR (unpacked plugin), CUTS (moments per part, 10), DISK_OPTIONS (mount options of
       the disk; noauto_da_alloc makes ext4 as unforgiving as file systems without that safeguard)
"""
import fcntl
import glob
import hashlib
import http.client
import json
import os
import shutil
import signal
import struct
import subprocess
import sys
import tarfile
import threading
import time
import urllib.error
import urllib.request
import zipfile

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
PC = "/var/tmp/pc"
DISK = f"{PC}/disk"
os.environ["ACC_WORK"] = f"{DISK}/work"
import lib  # noqa: E402

lib.set_mode("Full")
PLUGIN_DIR = os.environ.get("AF_PLUGIN_DIR", "/tmp/plugin")
CUTS = int(os.environ.get("CUTS", "10"))
OPTIONS = os.environ.get("DISK_OPTIONS", "")
MEDIA = "/tmp/pcm"
A, B, C = f"{MEDIA}/nas/Films", f"{MEDIA}/usb/Films", f"{MEDIA}/plain/Films"
CONFIG = f"/Plugins/{lib.PLUGIN_GUID}/Configuration"
BASES = set()
R = {}


def sh(*args, check=False):
    r = subprocess.run(args, capture_output=True, text=True)
    if check and r.returncode:
        raise RuntimeError(f"{args}: {r.stderr}")
    return r


# ---------------------------------------------------------------- the films
def film():
    path = "/tmp/pcm-film-20s.mkv"
    if not os.path.exists(path):
        sh(os.environ["FFMPEG"], "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=24:duration=20", "-f", "lavfi",
           "-i", "sine=duration=20", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", path, check=True)
    return path


FILM = open(film(), "rb").read()


def make_media():
    shutil.rmtree(MEDIA, ignore_errors=True)
    for folder, tag in ((A, "Nas"), (B, "Usb"), (C, "Only")):
        for n in range(4):
            os.makedirs(f"{folder}/{tag} Plain {n} (2001)")
            shutil.copy2(film(), f"{folder}/{tag} Plain {n} (2001)/{tag} Plain {n} (2001).mkv")
            if tag != "Only" and n % 2 == 0:
                with zipfile.ZipFile(f"{folder}/{tag} Zip {n} (2002).zip", "w", zipfile.ZIP_STORED) as z:
                    z.write(film(), f"{tag} Zip {n} (2002).mkv")
            elif tag != "Only":
                with tarfile.open(f"{folder}/{tag} Zip {n} (2002).tar.gz", "w:gz", compresslevel=1) as t:
                    t.add(film(), f"{tag} Zip {n} (2002).mkv")


def media_hash():
    h = hashlib.sha256()
    for root in (A, B, C):
        for d, dirs, files in sorted(os.walk(root)):
            dirs.sort()
            for f in sorted(files):
                p = os.path.join(d, f)
                h.update(p.encode() + open(p, "rb").read() + str(os.stat(p).st_mtime_ns).encode())
    return h.hexdigest()


# ---------------------------------------------------------------- the disk
def mount():
    os.makedirs(DISK, exist_ok=True)
    sh("mount", "-o", ",".join(["loop"] + ([OPTIONS] if OPTIONS else [])), f"{PC}/disk.img", DISK, check=True)


def unmount():
    """Takes the disk away, with any view still mounted in it, and waits until the image is free."""
    if sh("umount", DISK).returncode:
        sh("umount", "-l", DISK)
    for _ in range(150):
        if f"{PC}/disk.img" not in sh("losetup", "-a").stdout:
            return
        time.sleep(0.2)
    raise RuntimeError("the disk stays busy: " + sh("losetup", "-a").stdout + sh("ps", "ax").stdout)


def new_disk():
    if os.path.ismount(DISK):
        kill_all()
        unmount()
    os.makedirs(PC, exist_ok=True)
    if os.path.exists(f"{PC}/disk.img"):
        os.remove(f"{PC}/disk.img")
    sh("truncate", "-s", "3G", f"{PC}/disk.img", check=True)
    sh("mkfs.ext4", "-q", "-F", f"{PC}/disk.img", check=True)
    mount()


def store(name):
    os.sync()
    unmount()
    sh("cp", "--sparse=always", f"{PC}/disk.img", f"{PC}/{name}.img", check=True)
    mount()


def recall(name):
    if os.path.ismount(DISK):
        kill_all()
        unmount()
    sh("cp", "--sparse=always", f"{PC}/{name}.img", f"{PC}/disk.img", check=True)
    mount()


def kill_all():
    """Every process of the server at once, its helpers first."""
    for pattern in ("archivefolders-guard", "jellyfin.dll", f"-i .*{MEDIA}"):
        sh("pkill", "-KILL", "-f", pattern)
    sh("pkill", "-KILL", "-x", "ffmpeg|ffprobe")

    # No kernel after a power cut: whatever still waits for an answer from a view goes too.
    sh("sh", "-c", "mount -t fusectl none /sys/fs/fuse/connections; for a in /sys/fs/fuse/connections/*/abort; do echo 1 > $a; done; umount /sys/fs/fuse/connections")
    time.sleep(0.3)
    for line in open("/proc/self/mountinfo").read().splitlines():
        if " - fuse.archivefolders " in line:
            sh("umount", "-l", line.split()[4].replace("\\040", " "))


def power_cut():
    fd = os.open(DISK, os.O_RDONLY)
    fcntl.ioctl(fd, 0x8004587D, struct.pack("I", 2))  # EXT4_IOC_SHUTDOWN, EXT4_GOING_FLAGS_NOLOGFLUSH
    os.close(fd)
    kill_all()
    unmount()
    mount()


# ---------------------------------------------------------------- the server
def server():
    return lib.Server("server")


def play(jf, item):
    return jf.call("GET", f"/Videos/{item['Id']}/stream", query={"static": "true"}, raw=True)[2] == FILM


def names(only=("Nas", "Usb")):
    return sorted(f"{t} {k} {n}" for t in only for k in ("Plain", "Zip") for n in range(4))


def short(items):
    for i in items:
        i["Name"] = i["Name"].split(" (")[0]
    return items


def films(jf, library="Films"):
    return short(jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": lib.libraries(jf)[library]["ItemId"], "IncludeItemTypes": "Movie",
                                          "Fields": "Path", "userId": jf.user_id, "enableUserData": "true"})["Items"])


def wrong(s, folders=None, archives=True, marks=True, in_place=False):
    """What a person would find wrong, in words; empty when all is well."""
    jf, out = s.jf, []
    try:
        libs = lib.libraries(jf)
        items = films(jf)
        have = sorted(i["Name"] for i in items)
        want = [n for n in names() if archives or "Plain" in n]
        if have != want:
            out.append(f"films: missing {sorted(set(want) - set(have))}, twice {sorted({n for n in have if have.count(n) > 1})}, extra {sorted(set(have) - set(want))}")
        if marks:
            lost = [i["Name"] for i in items if not (i["UserData"]["Played"] and i["UserData"]["IsFavorite"])]
            if lost:
                out.append(f"marks lost: {sorted(lost)}")
        bad = []
        for i in items + films(jf, "Ordinary"):
            try:
                if not play(jf, i):
                    bad.append(i["Name"] + " (other bytes)")
            except urllib.error.HTTPError as e:
                bad.append(f"{i['Name']} ({e.code})")
            except http.client.IncompleteRead:
                bad.append(f"{i['Name']} (stopped)")  # its view went while a switch was being finished; asked again
        if bad:
            out.append(f"do not play: {bad}")
        if sorted(i["Name"] for i in films(jf, "Ordinary")) != sorted(f"Only Plain {n}" for n in range(4)):
            out.append("the ordinary library changed")
        locations = sorted(libs["Films"]["Locations"])
        if folders is not None and not folders(locations):
            out.append(f"folders: {locations}")
        lists = [i for i in jf.items(IncludeItemTypes="Playlist") if i["Name"] == "Evening"]
        entries = sorted(i["Name"] for i in short(jf.call("GET", f"/Playlists/{lists[0]['Id']}/Items", query={"userId": jf.user_id})["Items"])) if lists else None

        # A switch in place does not carry playlist entries of archive items (the settings page says so).
        if marks and entries != ([n for n in ("Nas Plain 0", "Nas Zip 0", "Usb Zip 1") if (archives and not in_place) or "Plain" in n]) and not (in_place and entries and "Nas Plain 0" in entries):
            out.append(f"playlist: {entries}")
    except (urllib.error.HTTPError, urllib.error.URLError, http.client.HTTPException, KeyError, OSError) as e:
        out.append(f"error: {e!r}")
    return out


def in_views(locations):
    return len(locations) == 2 and all("/archive-folders/views/" in p for p in locations)


def real(locations):
    return locations == sorted([A, B])


def either(locations):
    return in_views(locations) or real(locations)


def settle(s, limit=100, **expect):
    """Waits, touching nothing, until nothing is wrong (or the limit); then a library scan must change nothing."""
    t = time.time()
    while True:
        found = wrong(s, **expect)
        if not found or time.time() - t > limit:
            break
        time.sleep(3)
    took = round(time.time() - t)
    if not found:
        time.sleep(1)
        lib.wait_idle(s, settle=2)
        s.jf.scan()
        lib.wait_idle(s, settle=2)
        found = ["after a scan: " + w for w in wrong(s, **expect)]
    return found, took


def switch(s, full, in_place=False):
    last = lib.status(s.jf).get("LastSwitch")
    s.jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": ["Films"], "Full": full, "InPlace": in_place})
    for _ in range(600):
        time.sleep(0.1)
        st = lib.status(s.jf)
        if not st.get("Switching") and st.get("LastSwitch") != last:
            return st["LastSwitch"]
    raise TimeoutError("the switch did not end")


def base(name):
    """A server in the state a part starts from, on a disk image of its own."""
    if name in BASES:
        return
    new_disk()
    s = server()
    s.start(PLUGIN_DIR)
    s.jf.add_library("Films", "movies", [A, B])
    s.jf.add_library("Ordinary", "movies", [C])
    if name != "unscanned":
        s.jf.scan()
        lib.wait_idle(s)
        for i in films(s.jf):
            s.jf.call("POST", f"/UserPlayedItems/{i['Id']}", query={"userId": s.jf.user_id})
            s.jf.call("POST", f"/UserFavoriteItems/{i['Id']}", query={"userId": s.jf.user_id})
        ids = {i["Name"]: i["Id"] for i in films(s.jf)}
        s.jf.call("POST", "/Playlists", {"Name": "Evening", "Ids": [ids["Nas Plain 0"], ids["Nas Zip 0"], ids["Usb Zip 1"]], "UserId": s.jf.user_id, "MediaType": "Video"})
        if name in ("full", "inplace"):
            print(switch(s, True, name == "inplace"), flush=True)
            lib.wait_idle(s)
        assert not wrong(s, in_place=name == "inplace"), wrong(s, in_place=name == "inplace")
    s.stop()
    store(name)
    BASES.add(name)


def boot(first=False):
    s = server()
    s.start()
    if first:
        lib.wait_idle(s, settle=3)
        time.sleep(3)
    return s


def records(s):
    c = s.jf.call("GET", CONFIG)
    return {"token": c["Token"], "views": sorted(c["FullModeViews"]), "port": c["LoopbackPort"]}


def cuts(part, start, act, expect, during=None, end=None):
    """Cuts the power (or does what end does) at CUTS moments spread over the time the action takes."""
    base(start)
    before = media_hash()
    recall(start)
    s = boot(True)
    t = time.time()
    act(s)
    span = time.time() - t
    s.stop()
    rounds = []
    for n in range(CUTS):
        recall(start)
        s = boot(True)
        kept = records(s)
        at = span * (n + 0.5) / CUTS
        worker = threading.Thread(target=lambda s=s: quiet(act, s), daemon=True)
        worker.start()
        time.sleep(at)
        doing = quiet(during, s) if during else None
        (end or (lambda s: power_cut()))(s)
        try:
            s = boot()
            found, took = settle(s, **expect(s) if callable(expect) else expect)
            now = records(s) if part != "uninstall" else None
            if now and (now["port"] != kept["port"] or (part != "token" and now["token"] != kept["token"]) or not set(kept["views"]) <= set(now["views"])):
                found.append(f"records lost: {kept} -> {now}")
        except Exception as e:  # noqa: BLE001 - a server that does not come back is a result
            found, took = [f"the server did not come back: {e!r}"], None
        rounds.append({"cut after s": round(at, 2), "of s": round(span, 2), "wrong": found, "well after s": took, **({"was": doing} if doing else {})})
        print(part, n, json.dumps(rounds[-1]), flush=True)
        keep_log(part, n, found)
        s.stop()
    same = media_hash() == before
    judge(part, rounds, {"archives and films unchanged": same})


def quiet(f, *a):
    try:
        return f(*a)
    except Exception as e:  # noqa: BLE001 - the server dies under it
        return repr(e)[:100]


def keep_log(part, n, found):
    if found:
        out = f"{PC}/failed-{part}-{n}"
        shutil.rmtree(out, ignore_errors=True)
        shutil.copytree(f"{DISK}/work/server/log", out)
        for f in glob.glob(f"{DISK}/work/server/data/plugins/configurations/Jellyfin.Plugin.ArchiveFolders*"):
            shutil.copy2(f, out)


def judge(part, rounds, checks):
    ok = all(not r["wrong"] for r in rounds) and all(checks.values())
    R[part] = {"verdict": "PASS" if ok else "FAIL", "cuts": len(rounds), "bad": sum(1 for r in rounds if r["wrong"]), "checks": checks, "rounds": rounds}
    print("=====", part, R[part]["verdict"], f"{R[part]['bad']} of {len(rounds)} bad", checks, flush=True)


# ---------------------------------------------------------------- the parts
def part_idle():
    base("full")
    before, rounds = media_hash(), []

    def after(what, s, **expect):
        found, took = settle(s, **expect)
        rounds.append({"boot": what, "wrong": found, "well after s": took})
        print("idle", json.dumps(rounds[-1]), flush=True)
        keep_log("idle", len(rounds), found)

    recall("full")
    s = boot(True)
    power_cut()
    s = boot()
    after("as usual", s, folders=in_views)

    power_cut()
    lib.hide_fuse(True)
    try:
        s = boot()
        time.sleep(35)
        items = films(s.jf)
        bad = [i["Name"] for i in items if "Plain" in i["Name"] and not quiet(play, s.jf, i) is True]
        found = ([f"ordinary films do not play: {bad}"] if bad else []) + ([f"items lost: {len(items)} of 16"] if len(items) != 16 else [])
        rounds.append({"boot": "without FUSE: ordinary films play, no item lost", "wrong": found})
        print("idle", json.dumps(rounds[-1]), flush=True)
        power_cut()
    finally:
        lib.hide_fuse(False)
    s = boot()
    after("with FUSE again", s, folders=in_views)

    for kind in ("missing", "an empty mount point"):
        power_cut()
        os.rename(f"{MEDIA}/nas", f"{MEDIA}/nas.away")
        if kind != "missing":
            os.makedirs(A)
        s = boot()
        time.sleep(35)
        quiet(s.jf.scan)
        # The drive comes up: mounted over the folder, as a NAS or a USB disk is.
        if kind == "missing":
            os.makedirs(A)
        sh("mount", "--bind", f"{MEDIA}/nas.away/Films", A, check=True)
        after(f"before the drive was there ({kind})", s, folders=in_views)
        s.stop()
        for _ in range(20):
            if sh("umount", A).returncode == 0:
                break
            time.sleep(0.5)
        shutil.rmtree(f"{MEDIA}/nas")
        os.rename(f"{MEDIA}/nas.away", f"{MEDIA}/nas")
        s = boot()
        lib.wait_idle(s)
    s.stop()
    judge("idle", rounds, {"archives and films unchanged": media_hash() == before})


def part_on():
    cuts("on", "basic", lambda s: switch(s, True), dict(folders=either), lambda s: lib.status(s.jf).get("Switching"))


def part_off():
    cuts("off", "full", lambda s: switch(s, False), dict(folders=either), lambda s: lib.status(s.jf).get("Switching"))


def part_restart_on():
    cuts("restart-on", "basic", lambda s: switch(s, True), dict(folders=either), lambda s: lib.status(s.jf).get("Switching"), end=lambda s: s.stop())


def part_restart_off():
    cuts("restart-off", "full", lambda s: switch(s, False), dict(folders=either), lambda s: lib.status(s.jf).get("Switching"), end=lambda s: s.stop())


def part_inplace_on():
    cuts("inplace-on", "basic", lambda s: switch(s, True, True), dict(folders=real, in_place=True))


def part_inplace_off():
    cuts("inplace-off", "inplace", lambda s: switch(s, False), dict(folders=real, in_place=True))


def part_scan():
    def act(s):
        s.jf.scan()
        lib.wait_idle(s, settle=2)
    base("unscanned")
    cuts("scan", "unscanned", act, scanned)


def rescan(s):
    """A scan that has to look at everything again."""
    for root in (A, B):
        for n in range(4):
            os.utime(glob.glob(f"{root}/*Plain {n} (2001)")[0])
    s.jf.call("POST", "/Library/Refresh")
    time.sleep(1.2)
    lib.wait_idle(s, settle=1)


def part_scan_full():
    cuts("scan-full", "full", rescan, dict(folders=in_views))


def part_restart_scan():
    cuts("restart-scan", "full", rescan, dict(folders=in_views), end=lambda s: s.stop())


def scanned(s):
    """The scan was cut off: the next one (Jellyfin's schedule, or a person) completes it."""
    lib.wait_idle(s, settle=2)
    s.jf.scan()
    lib.wait_idle(s, settle=2)
    return dict(folders=real, marks=False)


def part_token():
    def act(s):
        s.jf.call("POST", "/ArchiveFolders/Token")
        time.sleep(1)
        lib.wait_idle(s, settle=2)

    # The scan the items need starts by itself.
    cuts("token", "basic", act, dict(folders=real))


def part_settings():
    """Saves settings without pause; whatever is on the disk after the cut must be one whole version."""
    base("basic")
    rounds, before = [], media_hash()
    for n in range(CUTS):
        recall("basic")
        s = boot(True)
        kept = records(s)
        cfg = s.jf.call("GET", CONFIG)
        stop = time.time() + 1.5 + 0.37 * n
        count = 0
        while time.time() < stop:
            count += 1
            cfg["MaxDepth"] = 3 + count % 5
            s.jf.call("POST", CONFIG, cfg)
        power_cut()
        path = glob.glob(f"{DISK}/work/server/data/plugins/configurations/Jellyfin.Plugin.ArchiveFolders.xml")
        size = os.path.getsize(path[0]) if path else None
        s = boot()
        found, took = settle(s, folders=real)
        if records(s) != kept:
            found.append(f"records lost: {kept} -> {records(s)}")
        rounds.append({"saves before the cut": count, "bytes in the settings file after it": size, "wrong": found, "well after s": took})
        print("settings", n, json.dumps(rounds[-1]), flush=True)
        keep_log("settings", n, found)
        s.stop()
    judge("settings", rounds, {"archives and films unchanged": media_hash() == before})


def part_disable():
    def act(s):
        p = lib.plugin(s.jf)
        s.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Disable")
        for _ in range(600):
            time.sleep(0.2)
            if real(sorted(lib.libraries(s.jf)["Films"]["Locations"])) and not (quiet(lib.status, s.jf) or {}).get("Switching"):
                break
        time.sleep(1)

    def enabled(s):
        # The administrator's own choice stands; enabled again, everything is back.
        p = lib.plugin(s.jf)
        if p["Status"] != "Active":
            lib.wait_plugin_updates(s)
            s.jf.call("POST", f"/Plugins/{p['Id']}/{p['Version']}/Enable")
            s.restart()
            quiet(s.jf.scan)
            lib.wait_idle(s, settle=2)
        return dict(folders=either)
    cuts("disable", "full", act, enabled)


def part_uninstall():
    def act(s):
        p = lib.plugin(s.jf)
        s.jf.call("DELETE", f"/Plugins/{p['Id']}/{p['Version']}")

    def after(s):
        p = lib.plugin(s.jf)
        lib.wait_idle(s, settle=2)
        if p is not None and p["Status"] == "Active":
            return dict(folders=either)
        quiet(s.jf.scan)
        lib.wait_idle(s, settle=2, plugin_signals=False)
        return dict(folders=real, archives=False)
    cuts("uninstall", "full", act, after)


# ---------------------------------------------------------------- under load
class Load:
    """Twelve viewers and a library scan after the other, until stopped or the server is gone."""

    def __init__(self, s):
        self.stop, self.bytes, self.streams, self.errors = threading.Event(), 0, 0, 0
        self.jf, self.items = s.jf, [i for i in films(s.jf) if "Zip" in i["Name"]] + [i for i in films(s.jf) if "Plain" in i["Name"]]
        self.threads = [threading.Thread(target=self.viewer, args=(n,), daemon=True) for n in range(12)] + [threading.Thread(target=self.scans, daemon=True)]
        for t in self.threads:
            t.start()

    def viewer(self, n):
        while not self.stop.is_set():
            i = self.items[n % len(self.items)]["Id"]
            how = f"stream?static=true&mediaSourceId={i}" if n % 4 else f"stream.ts?mediaSourceId={i}&videoCodec=h264&audioCodec=aac&videoBitRate=2000000&playSessionId=load{n}{self.streams}"
            try:
                req = urllib.request.Request(f"{self.jf.base}/Videos/{i}/{how}", headers={"Authorization": f'MediaBrowser Token="{self.jf.token}"'})
                with urllib.request.urlopen(req, timeout=20) as answer:
                    while not self.stop.is_set() and (chunk := answer.read(262144)):
                        self.bytes += len(chunk)
                self.streams += 1
            except (OSError, ValueError, http.client.HTTPException):
                self.errors += 1
                time.sleep(0.1)
            n += 4  # the next film, played the same way

    def scans(self):
        while not self.stop.is_set():
            quiet(self.jf.call, "POST", "/Library/Refresh")
            time.sleep(1.5)

    def end(self):
        self.stop.set()
        for t in self.threads:
            t.join(25)


def killed(s):
    """The server's process alone dies; it is started again at once, and again until it stays up (a service manager does that)."""
    pid = s.pid
    os.kill(pid, signal.SIGKILL)
    t = time.time()
    while time.time() - t < 90:
        s = server()
        quiet(s.start)
        if s.jf and s.jf.token and alive():
            return s, f"up {time.time() - t:.0f} s after the kill"
        time.sleep(1)
    raise RuntimeError("it cannot be started again after the kill: " + sh("sh", "-c", f"ps -eLo pid,stat,wchan:30,comm | grep -w {pid}").stdout)


def alive():
    try:
        return urllib.request.urlopen("http://localhost:8096/System/Info/Public", timeout=5).status == 200
    except OSError:
        return False


def under_load(part, start, folders):
    base(start)
    before, rounds = media_hash(), []
    ends = ("the power is cut", "the server is killed", "an orderly restart")
    for n in range(CUTS * len(ends)):
        end = ends[n % len(ends)]
        recall(start)
        s = boot(True)
        kept = records(s)
        load = Load(s)
        time.sleep(4 + 0.71 * (n // len(ends)))
        busy = f"{load.bytes / 1e6:.0f} MB read, {load.streams} films, {len(sh('pgrep', '-x', 'ffmpeg').stdout.split())} conversions running"
        note, took = "", None
        try:
            if end == "the power is cut":
                power_cut()
                s = boot()
            elif end == "the server is killed":
                s, note = killed(s)
            else:
                t = time.time()
                s.stop()
                note = f"stopped in {time.time() - t:.1f} s"
                s = boot()
            load.end()
            found, took = settle(s, folders=folders)
            if records(s) != kept:
                found.append(f"records lost: {kept} -> {records(s)}")
        except Exception as e:  # noqa: BLE001 - a server that does not come back is a result
            load.end()
            found = [f"the server did not come back: {e!r}"]
        rounds.append({"end": end, "load": busy, "note": note, "wrong": found, "well after s": took})
        print(part, n, json.dumps(rounds[-1]), flush=True)
        keep_log(part, n, found)
        kill_all() if found else s.stop()
    judge(part, rounds, {"archives and films unchanged": media_hash() == before,
                         "there was load every time": all(not r["load"].startswith("0 MB") for r in rounds)})


def part_load_basic():
    under_load("load-basic", "basic", real)


def part_load_full():
    under_load("load-full", "full", in_views)


def main():
    out = sys.argv[1]
    parts = sys.argv[2:] or ["idle", "on", "off", "restart-on", "restart-off", "inplace-on", "inplace-off", "scan", "scan-full", "restart-scan", "token", "settings", "disable", "uninstall", "load-basic", "load-full"]
    make_media()
    for part in parts:
        try:
            globals()["part_" + part.replace("-", "_")]()
        except Exception as e:  # noqa: BLE001 - record and carry on with the next part
            import traceback
            traceback.print_exc()
            R[part] = {"verdict": "ERROR", "error": repr(e)[:600]}
        finally:
            sh("umount", A)
            lib.hide_fuse(False)
            if os.path.isdir(f"{MEDIA}/nas.away"):
                shutil.rmtree(f"{MEDIA}/nas", ignore_errors=True)
                os.rename(f"{MEDIA}/nas.away", f"{MEDIA}/nas")
            with open(out, "w") as f:
                json.dump(R, f, indent=1)
    kill_all()
    unmount()
    results = {k: v["verdict"] for k, v in R.items()}
    print(results)
    sys.exit(any(v != "PASS" for v in results.values()))


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(1))
    main()
