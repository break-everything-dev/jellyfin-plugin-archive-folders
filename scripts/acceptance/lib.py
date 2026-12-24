"""Shared pieces of the acceptance suite: throwaway servers, the local plugin repository,
install/uninstall through the API, fixture helpers and result bookkeeping."""
import calendar
import glob
import hashlib
import json
import os
import re
import shutil
import signal
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from jf import Jellyfin  # noqa: E402

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
FIX = os.environ.get("JF_FIXTURES", "/tmp/jf-fixtures")
WORK = os.environ.get("ACC_WORK", "/var/tmp/acc")
PLUGIN_NAME = "Archive Folders"
PLUGIN_GUID = "5beb5bdc-8eab-4c7b-af95-22a14a9763f4"
REPO_PORT = int(os.environ.get("ACC_REPO_PORT", "8097"))
REPO_URL = f"http://127.0.0.1:{REPO_PORT}"
FEATURE_OPTIONS = dict(
    EnableChapterImageExtraction=True, ExtractChapterImagesDuringLibraryScan=True,
    EnableTrickplayImageExtraction=True, ExtractTrickplayImagesDuringLibraryScan=True,
)
KINDS = (("Movies", "movies"), ("Shows", "tvshows"), ("Music", "music"))
MARKER = re.compile(r"^http://127\.0\.0\.1:\d+/[0-9a-f]{32}/")

# The mode under test (T16): the suite runs every test once with MODE = "Basic", then "Full".
MODE = "Basic"
# Full mode puts a read-only view over every library folder, which hides the real files at that
# path from the harness too. The harness reaches them through a non-recursive bind of / (no FUSE
# submounts), the way an administrator reaches them through the host path of a Docker volume. Test
# set-up only (sudo in the sandbox); the plugin never needs it.
REALROOT = os.environ.get("ACC_REALROOT", "/mnt/realroot")
FUSE_HELPER = "/usr/bin/fusermount3"
FUSE_HIDDEN = FUSE_HELPER + ".hidden-by-acceptance-suite"


def set_mode(mode):
    global MODE
    MODE = mode


def realroot_mounted():
    """os.path.ismount cannot see a bind mount of the same file system (same device): ask the
    mount table instead."""
    global _REALROOT_SEEN
    if not _REALROOT_SEEN:
        with open("/proc/self/mountinfo") as f:
            _REALROOT_SEEN = any(line.split()[4] == REALROOT for line in f)
    return _REALROOT_SEEN


_REALROOT_SEEN = False


def ensure_realroot():
    if not realroot_mounted():
        subprocess.run(["sudo", "mkdir", "-p", REALROOT], check=True)
        subprocess.run(["sudo", "mount", "--bind", "/", REALROOT], check=True)


def real(path):
    """The real file at a path, below any Full mode view (the path itself in Basic mode)."""
    if MODE == "Full" and realroot_mounted() and not (path + "/").startswith(REALROOT + "/"):
        return REALROOT + os.path.abspath(path)
    return path


def hide_fuse(hidden):
    """Makes FUSE unavailable (or available again) on this host the way a host without the fuse3
    package is: the unprivileged helper is not there. libfuse runs it by its built-in path, so
    hiding it from PATH alone would not do. Test set-up only (sudo in the sandbox)."""
    if hidden and os.path.exists(FUSE_HELPER):
        subprocess.run(["sudo", "mv", FUSE_HELPER, FUSE_HIDDEN], check=True)
    elif not hidden and os.path.exists(FUSE_HIDDEN):
        subprocess.run(["sudo", "mv", FUSE_HIDDEN, FUSE_HELPER], check=True)


def fuse_hidden():
    return os.path.exists(FUSE_HIDDEN)


def archive_item(path, views=()):
    """Whether an item's path comes from inside an archive: in Basic mode a plugin URL; in Full mode
    a path with no real file under it (a separate view's path is first mapped to its real folder)."""
    if MODE == "Basic":
        return bool(MARKER.match(path or ""))
    for v in views:
        mp, src = v.get("MountPoint") or "", v.get("Source") or ""
        if mp and mp != src and (path == mp or path.startswith(mp + "/")):
            path = src + path[len(mp):]
            break
    return bool(path) and not os.path.lexists(real(path))

STORED = {"zip-store", "tar", "7z-store", "rar-store", "rar-multivolume", "rar-multivolume-old", "zip-split",
          "7z-split", "raw-split-zip", "raw-split-file", "nested-tar--tar", "nested-zip-store--zip-store"}


def timing_class(variant):
    """'stored', 'compressed' or 'nested' (nested variants are judged by whether any layer is compressed)."""
    if variant.startswith("nested-"):
        return "nested-stored" if variant in STORED else "nested-compressed"
    return "stored" if variant in STORED else "compressed"


def variants():
    only = os.environ.get("ACC_VARIANTS", "").split()
    return sorted(v for v in os.listdir(os.path.join(FIX, "archived")) if not only or v in only)


def log(msg):
    print(time.strftime("%H:%M:%S"), msg, flush=True)


class Results:
    """PASS / FAIL / NOT RUN per (mode, test), with details, written as JSON and text."""

    def __init__(self, out):
        self.out = out
        self.rows = []
        os.makedirs(out, exist_ok=True)

    def add(self, mode, test, verdict, detail, data=None):
        self.rows.append({"mode": mode, "test": test, "verdict": verdict, "detail": detail, "data": data})
        log(f"[{mode}] {test} {verdict}: {detail}")
        self.save()

    def save(self):
        with open(os.path.join(self.out, "results.json"), "w") as f:
            json.dump(self.rows, f, indent=1, default=str)
        with open(os.path.join(self.out, "summary.txt"), "w") as f:
            for mode in ("Basic", "Full"):
                rows = [r for r in self.rows if r["mode"] == mode]
                counts = {v: sum(1 for r in rows if r["verdict"] == v) for v in ("PASS", "FAIL", "NOT RUN")}
                f.write(f"{mode} mode: {counts['PASS']} pass, {counts['FAIL']} fail, {counts['NOT RUN']} not run\n")
                for r in rows:
                    f.write(f"  {r['test']:<5} {r['verdict']:<8} {r['detail']}\n")


class Server:
    """A throwaway Jellyfin under WORK/<name>."""

    def __init__(self, name, port=8096):
        self.name = name
        self.dir = os.path.join(WORK, name)
        self.port = port
        self.env = {}
        self.jf = None

    @property
    def pid(self):
        try:
            return int(open(os.path.join(self.dir, "pid")).read())
        except (OSError, ValueError):
            return None

    def fresh(self):
        self.stop()
        self.keep_logs()
        shutil.rmtree(self.dir, ignore_errors=True)
        return self

    def keep_logs(self):
        """Copies the server's own logs before its folder is wiped (the next mode reuses the name)."""
        logs = glob.glob(os.path.join(self.dir, "log", "log_*.log"))
        if logs:
            out = os.path.join(ROOT, "artifacts", "acceptance", "server-logs")
            os.makedirs(out, exist_ok=True)
            for path in logs:
                shutil.copy2(path, os.path.join(out, f"{MODE}-{self.name}-{time.strftime('%H%M%S')}-{os.path.basename(path)}"))

    def start(self, plugin_dir=None):
        # Another test server still on the port would silently receive this server's requests.
        try:
            urllib.request.urlopen(f"http://localhost:{self.port}/System/Info/Public", timeout=3)
            raise RuntimeError(f"port {self.port} is already in use by another server; not starting {self.name}")
        except (urllib.error.URLError, ConnectionError, TimeoutError):
            pass
        env = dict(os.environ, JF_PORT=str(self.port), **self.env)
        args = [os.path.join(ROOT, "scripts/acceptance/server.sh"), "start", self.dir]
        if plugin_dir:
            args.append(plugin_dir)
        subprocess.run(args, env=env, check=True, stdout=subprocess.DEVNULL)
        self.jf = Jellyfin(base=f"http://localhost:{self.port}")
        for attempt in range(5):
            try:
                self.jf.setup()
                break
            except (urllib.error.URLError, ConnectionError, TimeoutError):
                if attempt == 4:
                    raise
                time.sleep(3)
        return self.jf

    def stop(self):
        subprocess.run([os.path.join(ROOT, "scripts/acceptance/server.sh"), "stop", self.dir],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

    def restart(self):
        self.stop()
        return self.start()

    def logtext(self, since=None):
        text = ""
        for path in sorted(glob.glob(os.path.join(self.dir, "log", "*.log"))):
            text += open(path, errors="replace").read()
        if since:
            text = "\n".join(l for l in text.splitlines() if l[1:24] >= since)
        return text

    def log_mark(self):
        """A timestamp comparable with the log's '[yyyy-MM-dd HH:mm:ss.fff' prefix (UTC)."""
        return time.strftime("%Y-%m-%d %H:%M:%S.000", time.gmtime())

    def errors(self, since=None, ignore=()):
        lines = [l for l in self.logtext(since).splitlines() if "[ERR]" in l or "[FTL]" in l]
        return [l for l in lines if not any(re.search(p, l) for p in ignore)]

    def config_path(self, name):
        return os.path.join(self.dir, "config", name)

    def set_xml(self, name, element, value):
        """Set a simple element in a server XML config file (server stopped)."""
        path = self.config_path(name)
        text = open(path).read()
        if f"<{element}>" in text:
            text = re.sub(f"<{element}>.*?</{element}>", f"<{element}>{value}</{element}>", text, flags=re.S)
        elif f"<{element} />" in text:
            text = text.replace(f"<{element} />", f"<{element}>{value}</{element}>")
        else:
            text = re.sub(r"(</\w+>\s*)$", f"  <{element}>{value}</{element}>\n\\1", text)
        open(path, "w").write(text)

    def peak_rss_mb(self):
        try:
            for line in open(f"/proc/{self.pid}/status"):
                if line.startswith("VmHWM:"):
                    return int(line.split()[1]) / 1024
        except OSError:
            return None
        return None


class Repo:
    """dist/ served on 127.0.0.1 as the plugin repository."""

    def __init__(self):
        self.proc = None

    def start(self):
        if self.proc:
            return
        self.proc = subprocess.Popen([sys.executable, "-m", "http.server", str(REPO_PORT), "--bind", "127.0.0.1",
                                      "--directory", os.path.join(ROOT, "dist")],
                                     stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        time.sleep(1)

    def stop(self):
        if self.proc:
            self.proc.send_signal(signal.SIGTERM)
            self.proc.wait()
            self.proc = None


def package(version):
    """Builds dist/ for one version; returns the zip path."""
    out = subprocess.run([os.path.join(ROOT, "scripts/package.sh"), version, REPO_URL], capture_output=True, text=True,
                         env=dict(os.environ, NUGET_AUDIT="false"))
    if out.returncode:
        raise RuntimeError("packaging failed: " + out.stderr[-2000:])
    return out.stdout.strip().splitlines()[-1]


def use_local_repo(jf):
    jf.call("POST", "/Repositories", [{"Name": "Archive Folders (local test repository)", "Url": REPO_URL + "/manifest.json", "Enabled": True}])


def plugin(jf):
    """The plugin's entry; after an install or upgrade the server may list superseded versions too."""
    ours = [p for p in jf.call("GET", "/Plugins") if p["Id"].replace("-", "") == PLUGIN_GUID.replace("-", "")]
    ours.sort(key=lambda p: (p.get("Status") == "Active", tuple(int(x) for x in p["Version"].split("."))), reverse=True)
    return ours[0] if ours else None


def install(server, version):
    """Installs the plugin through the repository manifest and restarts. Returns the plugin entry."""
    jf = server.jf
    use_local_repo(jf)
    packages = jf.call("GET", "/Packages")
    pkg = next(p for p in packages if p.get("guid", p.get("Guid", "")).replace("-", "") == PLUGIN_GUID.replace("-", ""))
    jf.call("POST", "/Packages/Installed/" + urllib.parse.quote(pkg["name"]),
            query={"assemblyGuid": PLUGIN_GUID, "version": version, "repositoryUrl": REPO_URL + "/manifest.json"})
    deadline = time.time() + 120
    while time.time() < deadline:
        if glob.glob(os.path.join(server.dir, "data", "plugins", f"{PLUGIN_NAME}_{version}*", "*.dll")):
            break
        time.sleep(1)
    else:
        raise TimeoutError("package was not installed")
    server.restart()
    return plugin(server.jf)


def uninstall(server):
    p = plugin(server.jf)
    server.jf.call("DELETE", f"/Plugins/{p['Id']}/{p['Version']}")
    server.restart()


def wait_plugin_updates(server, timeout=120):
    """Waits until the server's own check for plugin updates, which it runs right after start-up, is
    over. That check writes every plugin's status back as it was when the check began, so an Enable or
    Disable sent while it runs is lost (Jellyfin 12.4, any plugin; DECISIONS 2026-12-17)."""
    with open(f"/proc/{server.pid}/stat") as f:
        ticks = int(f.read().rsplit(")", 1)[1].split()[19])
    with open("/proc/stat") as f:
        boot = next(int(line.split()[1]) for line in f if line.startswith("btime"))
    started = boot + ticks / os.sysconf("SC_CLK_TCK")
    deadline = time.time() + timeout
    while time.time() < deadline:
        task = next(t for t in server.jf.call("GET", "/ScheduledTasks") if t["Key"] == "PluginUpdates")
        ended = (task.get("LastExecutionResult") or {}).get("EndTimeUtc")
        if task["State"] == "Idle" and ended and calendar.timegm(time.strptime(ended[:19], "%Y-%m-%dT%H:%M:%S")) >= started:
            time.sleep(1)
            return
        time.sleep(1)
    raise TimeoutError("the server's check for plugin updates did not finish")


def status(jf):
    return jf.call("GET", "/ArchiveFolders/Status")


def plugin_config(jf):
    return jf.call("GET", f"/Plugins/{PLUGIN_GUID}/Configuration")


def set_plugin_config(jf, **changes):
    cfg = plugin_config(jf)
    cfg.update(changes)
    jf.call("POST", f"/Plugins/{PLUGIN_GUID}/Configuration", cfg)


def libraries(jf):
    return {f["Name"]: f for f in jf.call("GET", "/Library/VirtualFolders")}


def add_variant_libraries(jf, variant, root=None, features=True, monitor=False):
    root = root or (os.path.join(FIX, "plain") if variant == "plain" else os.path.join(FIX, "archived", variant))
    existing = libraries(jf)
    extra = dict(FEATURE_OPTIONS) if features else {}
    if monitor:
        extra["EnableRealtimeMonitor"] = True
    for kind, ct in KINDS:
        name = f"{kind} {variant}"
        if os.path.isdir(os.path.join(root, kind)) and name not in existing:
            jf.add_library(name, ct, [os.path.join(root, kind)], **extra)


def plugin_image_work(server):
    """Image jobs for archive items the plugin has running or waiting (0 without the plugin)."""
    try:
        return status(server.jf).get("ImageWorkPending", 0)
    except urllib.error.HTTPError:
        return 0


def server_refreshes(server):
    """The server's item refreshes waiting or running, as the plugin's status reports them (0 without
    the plugin: then only the scheduled scan and ffmpeg activity are seen)."""
    try:
        return status(server.jf).get("ServerRefreshes", 0)
    except urllib.error.HTTPError:
        return 0


def wait_idle(server, settle=6, timeout=1800, plugin_signals=True):
    """Waits until no ffmpeg/ffprobe child is running, the library scan is idle, the server's item
    refreshes (such as those requested through /Items/{id}/Refresh) are done and the plugin has no
    image work for archive items running or waiting. plugin_signals=False leaves out the two
    signals only the plugin reports, so a server with and one without the plugin are timed alike."""
    deadline = time.time() + timeout
    quiet = 0
    held = 0
    refresh_held = 0
    while time.time() < deadline:
        busy = subprocess.run(["pgrep", "-x", "ffmpeg|ffprobe"], capture_output=True).returncode == 0
        tasks = server.jf.call("GET", "/ScheduledTasks", query={"isHidden": "false"})
        running = any(t["State"] != "Idle" for t in tasks if t.get("Key") in ("RefreshLibrary",))
        images = plugin_image_work(server) if plugin_signals else 0
        refreshing = server_refreshes(server) if plugin_signals else 0
        if refreshing and not refresh_held:
            refresh_held = time.time()
        if images and not held:
            held = time.time()
        quiet = 0 if busy or running or images or refreshing else quiet + 1
        if quiet >= settle:
            if refresh_held:
                log(f"wait_idle: server item refreshes kept it busy for {time.time() - refresh_held:.0f} s")
            if held:
                log(f"wait_idle: plugin image work for archive items kept the server busy for {time.time() - held:.0f} s")
            return
        time.sleep(1)


def sha256(path, offset=0, length=None):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        f.seek(offset)
        h.update(f.read(length) if length is not None else f.read())
    return h.hexdigest()


def find_media_copies(roots, originals, exclude):
    """Files under roots whose size and hash equal one of the original media files (extracted media)."""
    sizes = {}
    for o in originals:
        sizes.setdefault(os.path.getsize(o), set()).add(sha256(o))
    hits = []
    exclude = [real(e) for e in exclude]
    for root in roots:
        # Through the real root in Full mode: what is on disk, not what the views show.
        for dirpath, _, files in os.walk(real(root)):
            if any(dirpath.startswith(e) for e in exclude):
                continue
            for name in files:
                path = os.path.join(dirpath, name)
                try:
                    size = os.path.getsize(path)
                except OSError:
                    continue
                if size in sizes and sha256(path) in sizes[size]:
                    hits.append(path)
    return hits


def du_mb(path):
    total = 0
    for dirpath, _, files in os.walk(real(path)):
        for name in files:
            try:
                total += os.lstat(os.path.join(dirpath, name)).st_blocks * 512
            except OSError:
                pass
    return total / 1024 / 1024


def stop_servers(keep=None):
    """Stops every test server under WORK except `keep` (after a crash left one running)."""
    for name in sorted(os.listdir(WORK)) if os.path.isdir(WORK) else []:
        if keep is not None and name == keep.name:
            continue
        if os.path.isfile(os.path.join(WORK, name, "pid")):
            Server(name).stop()


def server_without_type(type_name, jf_bin="/opt/jellyfin-12.4"):
    """A copy of the server in which one SharpCompress type does not exist, for T8's missing
    dependency (round 5 finding 4: no test hook in the plugin). Every file is a hard link to the
    installed server except SharpCompress.dll, which is a new file with the type's simple name
    changed in its metadata strings (same length, so nothing else moves); loading the type by name
    then fails exactly as it would if that SharpCompress lacked it. The installed server is never
    changed. Returns the copy's folder (for server.sh's JF_BIN)."""
    simple = type_name.rsplit(".", 1)[-1].encode()
    target = os.path.join(WORK, "jf-without-" + simple.decode())
    dll = os.path.join(target, "SharpCompress.dll")
    if not os.path.isdir(target):
        tmp = target + ".tmp"
        shutil.rmtree(tmp, ignore_errors=True)
        if subprocess.run(["cp", "-al", jf_bin, tmp], stderr=subprocess.DEVNULL).returncode != 0:
            shutil.rmtree(tmp, ignore_errors=True)
            subprocess.run(["cp", "-a", jf_bin, tmp], check=True)
        data = open(os.path.join(jf_bin, "SharpCompress.dll"), "rb").read()
        if data.count(b"\0" + simple + b"\0") != 1:
            raise RuntimeError(f"{type_name}: expected one type name entry in SharpCompress.dll")
        renamed = bytes([ord("X") if simple[0] != ord("X") else ord("Y")]) + simple[1:]
        os.remove(os.path.join(tmp, "SharpCompress.dll"))  # a hard link: never write through it
        with open(os.path.join(tmp, "SharpCompress.dll"), "wb") as f:
            f.write(data.replace(simple, renamed))
        os.rename(tmp, target)
    if open(dll, "rb").read().count(b"\0" + simple + b"\0") != 0:
        raise RuntimeError("the patched SharpCompress.dll still names " + type_name)
    return target

