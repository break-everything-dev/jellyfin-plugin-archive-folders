#!/usr/bin/env python3
"""Phase 1 spike evidence: plain libraries vs. spike (archive-backed, Http protocol) libraries of the
same content on one fresh Jellyfin 12.4 with the ArchiveSpike plugin. Prints a per-capability table.
usage: run_spike.py <fixtures-root> <variant>   (server already running with the spike installed)"""
import hashlib, json, os, sys, time, urllib.error
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "scripts", "acceptance"))
from jf import Jellyfin

root, variant = sys.argv[1], sys.argv[2]
j = Jellyfin(); j.setup()
have = {v["Name"] for v in j.call("GET", "/Library/VirtualFolders")}
for kind, ctype in [("Movies", "movies"), ("Shows", "tvshows"), ("Music", "music")]:
    for prefix, base in [("P", f"{root}/plain"), ("A", f"{root}/archived/{variant}")]:
        if f"{prefix}-{kind}" not in have:
            j.add_library(f"{prefix}-{kind}", ctype, [f"{base}/{kind}"], EnableTrickplayImageExtraction=True, ExtractTrickplayImagesDuringLibraryScan=True)
t = time.time(); j.scan(); print("scan seconds", round(time.time() - t, 1))
time.sleep(5); j.scan()

libs = {v["Name"]: v["ItemId"] for v in j.call("GET", "/Library/VirtualFolders")}

def norm(item):
    streams = [(s["Type"], s.get("Codec"), s.get("Language"), s.get("IsExternal"), s.get("DisplayTitle")) for s in item.get("MediaStreams") or []]
    src = (item.get("MediaSources") or [{}])[0]
    return {
        "Type": item["Type"], "Name": item["Name"], "Index": item.get("IndexNumber"), "ParentIndex": item.get("ParentIndexNumber"),
        "RunTime": item.get("RunTimeTicks"), "Streams": sorted(map(str, streams)), "Chapters": len(item.get("Chapters") or []),
        "Images": sorted((item.get("ImageTags") or {}).keys()), "Trickplay": bool(item.get("Trickplay")),
        "Protocol": src.get("Protocol"), "DirectPlay": src.get("SupportsDirectPlay"), "DirectStream": src.get("SupportsDirectStream"),
        "CanDownload": item.get("CanDownload"), "CanDelete": item.get("CanDelete"),
    }

def dump(lib):
    items = j.items(ParentId=libs[lib], Fields="Path,MediaSources,MediaStreams,Chapters,Trickplay,CanDownload,CanDelete")
    return {(i["Type"], i["Name"], i.get("IndexNumber")): (norm(i), i) for i in items}

def status(method, path, **kw):
    try:
        code, headers, body = j.call(method, path, raw=True, **kw)
        return code, body
    except urllib.error.HTTPError as e:
        return e.code, b""

report = []
for kind in ["Movies", "Shows", "Music"]:
    plain, arch = dump(f"P-{kind}"), dump(f"A-{kind}")
    for key in sorted(set(plain) | set(arch), key=str):
        if key not in plain or key not in arch:
            report.append((kind, key[1], "presence", "plain" if key in plain else "archive only", ""))
            continue
        (p, pi), (a, ai) = plain[key], arch[key]
        for field in p:
            if p[field] != a[field] and field != "Protocol":
                report.append((kind, key[1], field, p[field], a[field]))
        if a["Type"] in ("Movie", "Episode", "Audio"):
            original = pi["Path"]
            size = os.path.getsize(original)
            with open(original, "rb") as f:
                f.seek(size // 2); want = f.read(65536)
            kind_url = "Audio" if a["Type"] == "Audio" else "Videos"
            code, body = status("GET", f"/{kind_url}/{ai['Id']}/stream", query={"static": "true"}, headers={"Range": f"bytes={size // 2}-{size // 2 + 65535}"})
            report.append((kind, key[1], "static range stream", "ok", f"HTTP {code} bytes {'equal' if body[:65536] == want else 'DIFFER'}"))
            code, body = status("GET", f"/Items/{ai['Id']}/Download")
            pcode, pbody = status("GET", f"/Items/{pi['Id']}/Download")
            report.append((kind, key[1], "download", f"HTTP {pcode}", f"HTTP {code}"))
            if a["Type"] != "Audio":
                info = j.call("POST", f"/Items/{ai['Id']}/PlaybackInfo", {"DeviceProfile": {"DirectPlayProfiles": [], "TranscodingProfiles": [{"Container": "ts", "Type": "Video", "VideoCodec": "h264", "AudioCodec": "aac", "Protocol": "hls"}]}}, query={"userId": j.user_id, "StartTimeTicks": 0})
                url = info["MediaSources"][0].get("TranscodingUrl")
                code = None
                if url:
                    code, body = status("GET", url.split("?")[0].replace("master.m3u8", "main.m3u8"), query=dict(x.split("=", 1) for x in url.split("?")[1].split("&")))
                report.append((kind, key[1], "transcode playlist", "-", f"HTTP {code} url={'yes' if url else 'no'}"))
                ap = j.call("POST", f"/Items/{ai['Id']}/PlaybackInfo", {}, query={"userId": j.user_id})["MediaSources"][0]
                report.append((kind, key[1], "playback path given to clients", "-", f"{ap.get('Protocol')} {ap.get('Path', '')[:60]} directplay={ap.get('SupportsDirectPlay')}"))

for row in report:
    print(" | ".join(map(str, row)))
