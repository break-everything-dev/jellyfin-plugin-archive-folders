#!/usr/bin/env python3
"""What stands at a view path V when the view is not mounted (ADR 0004), measured without the
plugin: the library points at V; V is in turn a link to the real folder X, an empty folder, or
missing, and the server scans each time. Prints items, ids and watch state after each scan.

Usage: view_down.py <work dir> <port>."""
import json
import os
import shutil
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
import lib as L  # noqa: E402

WORK, PORT = sys.argv[1], int(sys.argv[2])
X, V = os.path.join(WORK, "X", "Movies"), os.path.join(WORK, "V", "Movies")


def state(jf):
    items = jf.items(IncludeItemTypes="Movie")
    return {os.path.basename(i["Path"]): {"id": i["Id"][:8], "played": i.get("UserData", {}).get("Played")} for i in items}


def scan(server):
    server.jf.scan()
    L.wait_idle(server, plugin_signals=False)
    return state(server.jf)


def main():
    shutil.rmtree(WORK, ignore_errors=True)
    shutil.copytree(os.path.join(L.FIX, "plain", "Movies"), X)
    os.makedirs(os.path.dirname(V))
    os.symlink(X, V)
    server = L.Server("exp-viewdown", port=PORT).fresh()
    jf = server.start()
    jf.add_library("Movies", "movies", [V])
    out = {"link": scan(server)}
    for i in jf.items(IncludeItemTypes="Movie"):
        jf.call("POST", f"/UserPlayedItems/{i['Id']}", query={"userId": jf.user_id})
    out["link, all played"] = state(jf)
    os.unlink(V)
    os.mkdir(V)
    out["empty folder"] = scan(server)
    os.rmdir(V)
    os.symlink(X, V)
    out["link again"] = scan(server)
    os.unlink(V)
    out["missing"] = scan(server)
    os.symlink(X, V)
    out["link after missing"] = scan(server)
    out["errors"] = [e[:200] for e in server.errors() if "plugin manifest" not in e][:5]
    print(json.dumps(out, indent=1))
    server.stop()


if __name__ == "__main__":
    main()
