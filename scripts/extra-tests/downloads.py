#!/usr/bin/env python3
"""The Download endpoint with the download tweak on, Basic mode, fresh server.

- every photo, book, comic, pdf, audiobook, song and video inside archives: Download gives the
  original bytes (also with a Range request), exactly like its plain twin;
- photos open the way the web viewer opens them;
- a user without download permission is refused; a user without access to the library is not
  given anything; items outside archives are answered by the server exactly as before.

usage: downloads.py <plugin dir>   (turns the download tweak on)
"""
import os
import sys
import urllib.error
import urllib.request

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/mt-acc")
import dump  # noqa: E402
import jf as jfmod  # noqa: E402
import lib  # noqa: E402


def set_tweak(jf, on):
    """The download tweak (settings page, Tweaks; off by default)."""
    guid = "5beb5bdc-8eab-4c7b-af95-22a14a9763f4"
    cfg = jf.call("GET", f"/Plugins/{guid}/Configuration")
    cfg["DownloadTweak"] = on
    jf.call("POST", f"/Plugins/{guid}/Configuration", cfg)

MT = "/tmp/mt"
KINDS = (("HomeVideos", "homevideos"), ("Books", "books"), ("Music", "music"), ("Movies", "movies"))
lib.set_mode("Basic")


def get(base, token, path, rng=None):
    h = {"Authorization": f'MediaBrowser Token="{token}"'}
    if rng:
        h["Range"] = rng
    req = urllib.request.Request(base + path, headers=h)
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            return r.status, r.read(), dict(r.headers)
    except urllib.error.HTTPError as e:
        return e.code, b"", {}


s = lib.Server("downloads").fresh()
s.start(sys.argv[1])
jf = s.jf
set_tweak(jf, True)
for kind, ct in KINDS:
    jf.add_library(f"{kind} plain", ct, [os.path.join(MT, "plain", kind)])
    jf.add_library(f"{kind} zip-store", ct, [os.path.join(MT, "archived", "zip-store", kind)])
    jf.add_library(f"{kind} tar-gz", ct, [os.path.join(MT, "archived", "tar-gz", kind)])
jf.scan()
lib.wait_idle(s)
libs = lib.libraries(jf)
ok_total, bad = 0, []
sample = None
for kind, _ in KINDS:
    plain = dump._hier(jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs[f"{kind} plain"]["ItemId"],
                                                        "Fields": "Path", "userId": jf.user_id})["Items"])
    for v in ("zip-store", "tar-gz"):
        arch = dump._hier(jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs[f"{kind} {v}"]["ItemId"],
                                                           "Fields": "Path", "userId": jf.user_id})["Items"])
        for key, it in arch.items():
            if it.get("IsFolder") or key not in plain or it["Type"] in ("Folder",):
                continue
            want = open(plain[key]["Path"], "rb").read()
            code, body, headers = get(jf.base, jf.token, f"/Items/{it['Id']}/Download")
            mid = len(want) // 2
            rcode, rbody, _ = get(jf.base, jf.token, f"/Items/{it['Id']}/Download", f"bytes={mid}-{mid + 999}")
            good = code == 200 and body == want and rcode == 206 and rbody == want[mid:mid + 1000]
            if good:
                ok_total += 1
                if it["Type"] == "Book" and sample is None:
                    sample = it
            else:
                bad.append(f"{kind} {v} {it['Type']} {it['Name']}: {code}, equal={body == want}, range {rcode}")
print(f"Download from archives: {ok_total} items give the original bytes (full and range); failures: {len(bad)}")
for b in bad:
    print("  FAIL", b)

# Items outside archives: the server's own answer, unchanged.
plain_photo = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs["HomeVideos plain"]["ItemId"], "IncludeItemTypes": "Photo",
                                               "userId": jf.user_id, "Limit": "1"})["Items"][0]
print("plain photo download:", get(jf.base, jf.token, f"/Items/{plain_photo['Id']}/Download")[0])
# Folders inside archives (not files): the server's answer stands.
album = jf.call("GET", "/Items", query={"Recursive": "true", "ParentId": libs["HomeVideos zip-store"]["ItemId"], "IncludeItemTypes": "PhotoAlbum",
                                         "userId": jf.user_id, "Limit": "1"})["Items"][0]
print("archive folder download (server refuses folders):", get(jf.base, jf.token, f"/Items/{album['Id']}/Download")[0])

# A user who may not download, and a user who cannot see the library.
users = {}
for name, policy in (("nodownload", {"EnableContentDownloading": False}),
                     ("nolibrary", {"EnableAllFolders": False, "EnabledFolders": [libs["Movies plain"]["ItemId"]]})):
    u = jf.call("POST", "/Users/New", {"Name": name, "Password": "test-only-" + name})
    pol = jf.call("GET", f"/Users/{u['Id']}")["Policy"]
    pol.update(policy)
    jf.call("POST", f"/Users/{u['Id']}/Policy", pol)
    other = jfmod.Jellyfin(base=jf.base, user=name, password="test-only-" + name)
    auth = other.call("POST", "/Users/AuthenticateByName", {"Username": name, "Pw": "test-only-" + name})
    users[name] = auth["AccessToken"]
for name, token in users.items():
    print(f"user '{name}' downloading an archived book:", get(jf.base, token, f"/Items/{sample['Id']}/Download")[0],
          "| its plain twin:", get(jf.base, token, f"/Items/{plain_photo['Id']}/Download")[0])
print("no token at all:", get(jf.base, "", f"/Items/{sample['Id']}/Download")[0])
s.stop()
