#!/usr/bin/env python3
"""Opens every photo the way the Jellyfin web 12.4 photo viewer does (slideshow.js getImgUrl):
backdrop image if the item has one; else, for a Photo when the user may download, the Download
URL; else the Primary image. Fresh server: Basic mode; Basic mode with the download tweak on;
Basic mode with downloading switched off for the user; Full mode."""
import io
import os
import sys
import urllib.error
import urllib.request

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/mt-acc")
import lib  # noqa: E402
from PIL import Image  # noqa: E402


def set_tweak(jf, on):
    """The download tweak (settings page, Tweaks; off by default)."""
    guid = "5beb5bdc-8eab-4c7b-af95-22a14a9763f4"
    cfg = jf.call("GET", f"/Plugins/{guid}/Configuration")
    cfg["DownloadTweak"] = on
    jf.call("POST", f"/Plugins/{guid}/Configuration", cfg)

MT = "/tmp/mt"


def viewer_url(item, may_download):
    if item.get("BackdropImageTags"):
        return f"/Items/{item['Id']}/Images/Backdrop/0"
    if item.get("MediaType") == "Photo" and may_download:
        return f"/Items/{item['Id']}/Download"
    return f"/Items/{item['Id']}/Images/Primary"


def open_photo(jf, url):
    req = urllib.request.Request(jf.base + url, headers={"Authorization": f'MediaBrowser Token="{jf.token}"'})
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            img = Image.open(io.BytesIO(r.read()))
            return f"shown ({img.format} {img.size[0]}x{img.size[1]})"
    except urllib.error.HTTPError as e:
        return f"BROKEN (HTTP {e.code})"


def report(s, label):
    jf = s.jf
    policy = jf.call("GET", f"/Users/{jf.user_id}")["Policy"]
    may = policy.get("EnableContentDownloading")
    libs = lib.libraries(jf)
    print(f"--- {label}: plugin mode {lib.status(jf).get('Mode')}, user may download: {may}")
    for name in ("HomeVideos plain", "HomeVideos zip-store", "HomeVideos tar-gz"):
        its = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs[name]["ItemId"], "userId": jf.user_id,
                                               "IncludeItemTypes": "Photo", "SortBy": "SortName"})["Items"]
        results = [(it["Name"], viewer_url(it, may).split("/")[-1], open_photo(jf, viewer_url(it, may))) for it in its]
        shown = sum(r[2].startswith("shown") for r in results)
        print(f"{name:22} {shown}/{len(results)} photos open | via {sorted({r[1] for r in results})} | "
              + "; ".join(f"{n}: {r}" for n, _, r in results if not r.startswith("shown")))


s = lib.Server("photo-viewer").fresh()
s.start(os.environ.get("AF_PLUGIN_DIR", "/tmp/plugin"))
jf = s.jf
lib.set_mode("Basic")
for v in ("plain", "zip-store", "tar-gz"):
    jf.add_library(f"HomeVideos {v}", "homevideos", [os.path.join(MT, "plain" if v == "plain" else f"archived/{v}", "HomeVideos")])
jf.scan()
lib.wait_idle(s)
report(s, "Basic mode, after the scan finished")
set_tweak(jf, True)
report(s, "Basic mode, download tweak on")
set_tweak(jf, False)

user = jf.call("GET", f"/Users/{jf.user_id}")
policy = dict(user["Policy"], EnableContentDownloading=False)
jf.call("POST", f"/Users/{jf.user_id}/Policy", policy)
report(s, "Basic mode, downloading switched off for this user")
policy["EnableContentDownloading"] = True
jf.call("POST", f"/Users/{jf.user_id}/Policy", policy)

lib.set_mode("Full")
last = lib.status(jf).get("LastSwitch")
jf.call("POST", "/ArchiveFolders/FullMode", {"Libraries": ["HomeVideos zip-store", "HomeVideos tar-gz"], "Full": True, "InPlace": False})
import time  # noqa: E402
while lib.status(jf).get("Switching") or lib.status(jf).get("LastSwitch") == last:
    time.sleep(2)
lib.wait_idle(s)
report(s, "Full mode")
s.stop()
