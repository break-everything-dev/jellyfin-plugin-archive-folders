#!/usr/bin/env python3
"""The plugin's settings page, run in a headless browser against a real server.

Jellyfin's web client is not built here, so the page runs with a thin stand-in for the two web
client objects it uses (ApiClient, Dashboard) that pass every call to the real server API. That
checks the page's own script (loading, the mode choice, the tweak, saving, the per-library
buttons) but not Jellyfin's styling.

usage: settings_page.py OUT.json   (env AF_PLUGIN_DIR)
"""
import json
import os
import sys
import time

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/acc-extra")
import lib  # noqa: E402
from playwright.sync_api import sync_playwright  # noqa: E402

PAGE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src", "Jellyfin.Plugin.ArchiveFolders", "Configuration", "configPage.html")
GUID = "5beb5bdc-8eab-4c7b-af95-22a14a9763f4"
OUT = sys.argv[1]
R = {"console errors": []}

STUB = """<script>
var AF_TOKEN = '%s';
function afHeaders(json) { var h = { 'Authorization': 'MediaBrowser Token="' + AF_TOKEN + '"' }; if (json) { h['Content-Type'] = 'application/json'; } return h; }
window.ApiClient = {
  getUrl: function (p) { return '/' + p; },
  fetch: function (o) { return fetch(o.url, { method: o.type || 'GET', headers: afHeaders(false) }).then(function (r) { return r.json(); }); },
  ajax: function (o) { return fetch(o.url, { method: o.type, body: o.data, headers: afHeaders(true) }).then(function (r) { if (!r.ok) { throw new Error(r.status); } }); },
  getPluginConfiguration: function (id) { return fetch('/Plugins/' + id + '/Configuration', { headers: afHeaders(false) }).then(function (r) { return r.json(); }); },
  updatePluginConfiguration: function (id, c) { return fetch('/Plugins/' + id + '/Configuration', { method: 'POST', body: JSON.stringify(c), headers: afHeaders(true) }).then(function () { return {}; }); }
};
window.Dashboard = { showLoadingMsg: function () {}, hideLoadingMsg: function () {}, processPluginConfigurationUpdateResult: function () {} };
</script>"""


def config(jf):
    return jf.call("GET", f"/Plugins/{GUID}/Configuration")


def libs(jf):
    return {l["Name"]: l["Full"] for l in lib.status(jf)["Libraries"]}


def wait(page, cond, limit=120):
    """Polls while letting the browser run (Playwright answers dialogs only while it is called)."""
    t = time.time()
    while time.time() - t < limit:
        if cond():
            return round(time.time() - t)
        page.wait_for_timeout(3000)
    return None


s = lib.Server("settings-page").fresh()
s.start(os.environ.get("AF_PLUGIN_DIR", "/tmp/plugin"))
jf = s.jf
jf.add_library("Films", "movies", ["/tmp/mf/a/Movies"])
jf.add_library("More", "movies", ["/tmp/mf/c/Films"])
jf.scan()
lib.wait_idle(s)
html = open(PAGE).read().replace("<body>", "<body>" + STUB % jf.token, 1)
dialogs = []

with sync_playwright() as p:
    browser = p.chromium.launch(executable_path="/usr/bin/google-chrome", args=["--no-sandbox"])
    page = browser.new_page()
    page.on("console", lambda m: R["console errors"].append(m.text) if m.type == "error" else None)
    page.on("pageerror", lambda e: R["console errors"].append(str(e)))
    page.on("dialog", lambda d: (dialogs.append(d.message[:120]), d.accept()))
    # Served from the server's own origin, so the page's API calls are same-origin as in Jellyfin.
    page.route("**/af-settings-test.html", lambda route: route.fulfill(status=200, content_type="text/html", body=html))
    page.goto(jf.base + "/af-settings-test.html")
    page.evaluate("document.querySelector('#ArchiveFoldersConfigPage').dispatchEvent(new Event('pageshow'))")
    page.wait_for_function("document.querySelector('#afMode').textContent.indexOf('Current mode') === 0", timeout=30000)
    q = lambda sel, prop: page.eval_on_selector(sel, f"e => e.{prop}")  # noqa: E731
    R["1 loaded"] = {"mode line": q("#afMode", "textContent"), "mode choice": q("#afModeChoice", "value"),
                     "tweak box": q("#afDownloadTweak", "checked"), "Full on button enabled": not q("#afFullOn", "disabled"),
                     "README link": q("#ArchiveFoldersConfigForm a", "href")}

    # The administrator turns the tweak on and chooses Full mode for every library, then saves.
    page.check("#afDownloadTweak")
    page.select_option("#afModeChoice", "full")
    page.click("#ArchiveFoldersConfigForm button[type=submit]")
    R["2 saved Full for every library + tweak"] = {
        "seconds until both libraries are in Full mode": wait(page, lambda: all(libs(jf).values())),
        "config": {k: config(jf)[k] for k in ("FullModeForAll", "ForceBasicMode", "DownloadTweak")}}
    page.wait_for_timeout(2000)
    page.evaluate("afLoadStatus()")
    page.wait_for_timeout(2000)
    R["2 saved Full for every library + tweak"].update({
        "Full on button enabled": not q("#afFullOn", "disabled"), "Full off button enabled": not q("#afFullOff", "disabled"),
        "note": q("#afPerLibraryNote", "textContent"), "mode line": q("#afMode", "textContent")})

    page.select_option("#afModeChoice", "basic")
    page.click("#ArchiveFoldersConfigForm button[type=submit]")
    R["3 saved Basic for every library"] = {
        "seconds until both libraries are back in Basic mode": wait(page, lambda: not any(libs(jf).values())),
        "config": {k: config(jf)[k] for k in ("FullModeForAll", "ForceBasicMode", "DownloadTweak")}}

    page.uncheck("#afDownloadTweak")
    page.select_option("#afModeChoice", "choose")
    page.click("#ArchiveFoldersConfigForm button[type=submit]")
    page.wait_for_timeout(3000)
    page.wait_for_timeout(2000)
    page.evaluate("afLoadStatus()")
    page.wait_for_timeout(2000)
    R["4 saved per library, tweak off"] = {"config": {k: config(jf)[k] for k in ("FullModeForAll", "ForceBasicMode", "DownloadTweak")},
                                           "Full on button enabled": not q("#afFullOn", "disabled"), "note": q("#afPerLibraryNote", "textContent")}
    # Reload: the page shows what is saved.
    page.goto(jf.base + "/af-settings-test.html")
    page.evaluate("document.querySelector('#ArchiveFoldersConfigPage').dispatchEvent(new Event('pageshow'))")
    page.wait_for_function("document.querySelector('#afMode').textContent.indexOf('Current mode') === 0", timeout=30000)
    R["5 reloaded"] = {"mode choice": q("#afModeChoice", "value"), "tweak box": q("#afDownloadTweak", "checked")}
    browser.close()

R["confirmation dialogs"] = dialogs
s.stop()
json.dump(R, open(OUT, "w"), indent=1)
print(json.dumps(R, indent=1))
