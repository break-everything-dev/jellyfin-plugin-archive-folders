#!/usr/bin/env python3
"""Resumable downloader: dl.py URL OUT  |  dl.py --nuget Id Version [Id Version ...]"""
import sys, os, time, urllib.request, urllib.error, zipfile

def fetch(url, out, tries=60):
    for attempt in range(tries):
        have = os.path.getsize(out) if os.path.exists(out) else 0
        req = urllib.request.Request(url, headers={"Range": f"bytes={have}-"} if have else {})
        try:
            with urllib.request.urlopen(req, timeout=30) as r:
                total = None
                cr = r.headers.get("Content-Range")
                if cr and "/" in cr: total = int(cr.split("/")[1])
                elif r.status == 200:
                    have = 0; total = int(r.headers.get("Content-Length") or 0) or None
                mode = "ab" if have and r.status == 206 else "wb"
                with open(out, mode) as f:
                    while True:
                        b = r.read(1 << 16)
                        if not b: break
                        f.write(b)
                size = os.path.getsize(out)
                if total is None or size == total: return True
        except urllib.error.HTTPError as e:
            if e.code == 416: return True
            if e.code == 404: print("404", url); return False
        except Exception as e:
            pass
        time.sleep(1)
    return False

if sys.argv[1] == "--nuget":
    args = sys.argv[2:]
    ok = True
    for i in range(0, len(args), 2):
        pid, ver = args[i].lower(), args[i+1].lower()
        out = f"/tmp/nuget-local/{pid}.{ver}.nupkg"
        try:
            zipfile.ZipFile(out).testzip(); print("have", pid, ver); continue
        except Exception: pass
        r = fetch(f"https://api.nuget.org/v3-flatcontainer/{pid}/{ver}/{pid}.{ver}.nupkg", out)
        try:
            zipfile.ZipFile(out).testzip(); print("ok", pid, ver)
        except Exception:
            print("FAIL", pid, ver, r); ok = False
    sys.exit(0 if ok else 1)
else:
    sys.exit(0 if fetch(sys.argv[1], sys.argv[2]) else 1)
