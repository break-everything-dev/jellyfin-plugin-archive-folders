#!/usr/bin/env python3
"""Kickoff 5 item 7: what a stock Jellyfin (no plugin) answers when an item's files cannot be
deleted: a film in a read-only folder (0555, file 0444), as the server's user. Compared with the
answer for an archive item through a Full mode view (T21: 500, "Access to the path ... is denied").
Usage: delete_readonly.py <work dir> <port> <out.json>"""
import json
import os
import shutil
import stat
import sys
import urllib.error

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
import lib as L  # noqa: E402

WORK, PORT, OUT = sys.argv[1], int(sys.argv[2]), sys.argv[3]
shutil.rmtree(WORK, ignore_errors=True)
lib_root = os.path.join(WORK, "Movies")
folder = os.path.join(lib_root, "Locked Film (2001)")
os.makedirs(folder)
film = os.path.join(folder, "Locked Film (2001).mkv")
shutil.copy2(os.path.join(L.FIX, "plain", "Movies", "Loose Movie (2015).mkv"), film)
loose = os.path.join(lib_root, "Loose Locked (2002).mkv")
shutil.copy2(os.path.join(L.FIX, "plain", "Movies", "Loose Movie (2015).mkv"), loose)
server = L.Server("exp-delete", port=PORT).fresh()
jf = server.start()
jf.add_library("Films", "movies", [lib_root])
jf.scan()
L.wait_idle(server, plugin_signals=False)
os.chmod(film, 0o444)
os.chmod(folder, 0o555)
os.chmod(loose, 0o444)
os.chmod(lib_root, 0o555)
result = {}
mark = server.log_mark()
for i in jf.items(IncludeItemTypes="Movie", Fields="Path"):
    try:
        jf.call("DELETE", f"/Items/{i['Id']}")
        code = 204
    except urllib.error.HTTPError as e:
        code = e.code
    result[i["Path"]] = {"status": code, "file still there": os.path.exists(i["Path"])}
result["log"] = [l for l in server.logtext(mark).splitlines() if "[ERR]" in l or "[WRN]" in l][:6]
server.stop()
for p in (lib_root, folder):
    os.chmod(p, stat.S_IRWXU)
shutil.rmtree(WORK, ignore_errors=True)
json.dump(result, open(OUT, "w"), indent=1)
print(json.dumps(result, indent=1))
