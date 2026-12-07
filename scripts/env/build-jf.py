#!/usr/bin/env python3
"""Restore + publish Jellyfin 12.4 despite a flaky network: missing or corrupt packages are
fetched resumably into /tmp/nuget-local (see /tmp/dl.py), then restore is retried."""
import re, subprocess, os
log = open("/tmp/jf-build.log", "a")
def run(cmd, out):
    with open(out, "w") as f:
        return subprocess.run(cmd, cwd="/tmp/src/jellyfin", stdout=f, stderr=subprocess.STDOUT).returncode
for attempt in range(12):
    rc = run(["dotnet", "restore", "Jellyfin.Server/Jellyfin.Server.csproj", "--configfile", "/tmp/nuget-local.config"], "/tmp/jf-restore.log")
    if rc == 0:
        log.write("restore ok\n"); log.flush(); break
    text = open("/tmp/jf-restore.log").read()
    want = set()
    for m in re.finditer(r"Failed to download package '([^']+)'", text):
        spec = m.group(1)
        m2 = re.match(r"^(.+?)\.(\d+\.\d+\.\d+(?:\.\d+)?(?:-[\w.]+)?)$", spec)
        if m2: want.add((m2.group(1), m2.group(2)))
    for m in re.finditer(r"Package '([^ ']+) ([^ ']+)' from source '/tmp/nuget-local': The package integrity", text):
        pid, ver = m.group(1), m.group(2)
        p = f"/tmp/nuget-local/{pid.lower()}.{ver.lower()}.nupkg"
        if os.path.exists(p): os.remove(p)
        want.add((pid, ver))
    log.write(f"restore attempt {attempt} failed; fetching {sorted(want)}\n"); log.flush()
    if want:
        args = [x for pair in sorted(want) for x in pair]
        subprocess.run(["python3", "/tmp/dl.py", "--nuget", *args], stdout=log, stderr=subprocess.STDOUT)
rc = run(["dotnet", "publish", "Jellyfin.Server/Jellyfin.Server.csproj", "-c", "Release", "-o", "/opt/jellyfin-12.4", "--no-restore",
          "--self-contained", "false", "-p:DebugSymbols=false", "-p:DebugType=none"], "/tmp/jf-publish.log")
log.write(f"PUBLISH EXIT {rc}\n")
