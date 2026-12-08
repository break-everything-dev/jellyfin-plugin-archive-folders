#!/usr/bin/env python3
"""Measures what Jellyfin 12.4 does when a library folder is repointed from X to another path V
(ADR 0004), with no plugin installed. V is a symbolic link to X, so this also shows how the server
treats a library folder reached through a link (the "link at V when the view is down" idea).

Usage: repoint.py <work dir> <port> [films N]. With "films N" the library is N copies of one
small film (scan cost at size, default library options) instead of the plain fixtures. Copies the plain fixtures to <work>/X, starts a throwaway
server, scans, sets watch state and a playlist, repoints both libraries to <work>/V/<name> through
the public HTTP API, scans again, and prints what changed as JSON."""
import json
import os
import shutil
import sys
import time

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
import lib as L  # noqa: E402

WORK, PORT = sys.argv[1], int(sys.argv[2])
FILMS = int(sys.argv[4]) if len(sys.argv) > 4 and sys.argv[3] == "films" else 0
X, V = os.path.join(WORK, "X"), os.path.join(WORK, "V")


def snapshot(jf):
    items = jf.items(IncludeItemTypes="Movie,Episode", Fields="Path,ImageTags,Trickplay,MediaStreams,DateCreated")
    out = {}
    for i in items:
        rel = i["Path"].split("/", 4)[-1]
        rel = os.path.relpath(i["Path"], X if i["Path"].startswith(X) else V)
        ud = i.get("UserData", {})
        out[rel] = {"id": i["Id"], "images": sorted((i.get("ImageTags") or {}).keys()), "trickplay": bool(i.get("Trickplay")),
                    "played": ud.get("Played"), "fav": ud.get("IsFavorite"), "resume": ud.get("PlaybackPositionTicks"),
                    "streams": len(i.get("MediaStreams") or []), "created": i.get("DateCreated")}
    return out


def ffprobe_count(server):
    return server.logtext().count("ffprobe")


def films():
    """Scan cost at size: N films, default options, first scan against the scan after a repoint."""
    shutil.rmtree(WORK, ignore_errors=True)
    os.makedirs(V)
    lib_root = os.path.join(X, "Films")
    for i in range(FILMS):
        d = os.path.join(lib_root, f"Film {i:04d} (2000)")
        os.makedirs(d)
        shutil.copy2(os.path.join(L.FIX, "plain", "Movies", "Loose Movie (2015).mkv"), os.path.join(d, f"Film {i:04d} (2000).mkv"))
    os.symlink(lib_root, os.path.join(V, "Films"))
    server = L.Server("exp-repoint", port=PORT).fresh()
    jf = server.start()
    jf.add_library("Films", "movies", [lib_root])
    t = time.time()
    jf.scan()
    L.wait_idle(server, plugin_signals=False)
    first = time.time() - t
    t = time.time()
    jf.scan()
    L.wait_idle(server, plugin_signals=False)
    unchanged = time.time() - t
    t = time.time()
    jf.call("POST", "/Library/VirtualFolders/Paths", {"Name": "Films", "PathInfo": {"Path": os.path.join(V, "Films")}}, query={"refreshLibrary": "false"})
    jf.call("DELETE", "/Library/VirtualFolders/Paths", query={"name": "Films", "path": lib_root, "refreshLibrary": "false"})
    jf.scan()
    L.wait_idle(server, plugin_signals=False)
    repointed = time.time() - t
    count = len(jf.items(IncludeItemTypes="Movie"))
    print(json.dumps({"films": FILMS, "items_after": count, "first_scan_s": round(first, 1), "rescan_unchanged_s": round(unchanged, 1), "repoint_and_scan_s": round(repointed, 1)}))
    server.stop()


def main():
    if FILMS:
        films()
        return
    shutil.rmtree(WORK, ignore_errors=True)
    os.makedirs(V)
    for kind in ("Movies", "Shows"):
        shutil.copytree(os.path.join(L.FIX, "plain", kind), os.path.join(X, kind))
        os.symlink(os.path.join(X, kind), os.path.join(V, kind))
    server = L.Server("exp-repoint", port=PORT).fresh()
    jf = server.start()
    jf.add_library("Movies", "movies", [os.path.join(X, "Movies")], **L.FEATURE_OPTIONS)
    jf.add_library("Shows", "tvshows", [os.path.join(X, "Shows")], **L.FEATURE_OPTIONS)
    t = time.time()
    jf.scan()
    L.wait_idle(server, plugin_signals=False)
    first_scan = time.time() - t
    before = snapshot(jf)
    by_name = {os.path.basename(k): v for k, v in before.items()}
    sintel = next(v for k, v in by_name.items() if k.startswith("Sintel"))
    bbb = next(v for k, v in by_name.items() if k.startswith("Big Buck"))
    ep = next(v for k, v in by_name.items() if "S01E01" in k)
    jf.call("POST", f"/UserPlayedItems/{sintel['id']}", query={"userId": jf.user_id})
    jf.call("POST", f"/UserFavoriteItems/{bbb['id']}", query={"userId": jf.user_id})
    jf.call("POST", f"/UserItems/{bbb['id']}/UserData", {"PlaybackPositionTicks": 300_000_000}, query={"userId": jf.user_id})
    jf.call("POST", f"/UserPlayedItems/{ep['id']}", query={"userId": jf.user_id})
    playlist = jf.call("POST", "/Playlists", {"Name": "Carry test", "Ids": [sintel["id"], ep["id"]], "UserId": jf.user_id, "MediaType": "Video"})["Id"]
    before = snapshot(jf)
    probes0 = ffprobe_count(server)
    metadata0 = sorted(os.listdir(os.path.join(server.dir, "data", "metadata", "library")))

    t = time.time()
    for kind in ("Movies", "Shows"):
        jf.call("POST", "/Library/VirtualFolders/Paths", {"Name": kind, "PathInfo": {"Path": os.path.join(V, kind)}}, query={"refreshLibrary": "false"})
        jf.call("DELETE", "/Library/VirtualFolders/Paths", query={"name": kind, "path": os.path.join(X, kind), "refreshLibrary": "false"})
    jf.scan()
    L.wait_idle(server, plugin_signals=False)
    second_scan = time.time() - t
    after = snapshot(jf)
    entries = jf.call("GET", f"/Playlists/{playlist}/Items", query={"userId": jf.user_id})["Items"]
    result = {
        "first_scan_s": round(first_scan, 1), "repoint_and_scan_s": round(second_scan, 1),
        "ffprobe_log_mentions_before": probes0, "ffprobe_log_mentions_added_by_repoint": ffprobe_count(server) - probes0,
        "paths_after": sorted({i["Path"].rsplit("/", 2)[0] for i in jf.items(IncludeItemTypes="Movie,Episode")}),
        "same_ids": sum(1 for k in before if k in after and before[k]["id"] == after[k]["id"]), "items_before": len(before), "items_after": len(after),
        "before": before, "after": after,
        "playlist_entries_after": [e["Name"] for e in entries],
        "metadata_buckets_before": len(metadata0),
        "metadata_buckets_after": len(os.listdir(os.path.join(server.dir, "data", "metadata", "library"))),
        "errors": server.errors()[:5],
    }
    print(json.dumps(result, indent=1))
    server.stop()


if __name__ == "__main__":
    main()
