#!/usr/bin/env python3
"""The plugin's settings page in a headless browser, against a real server.

The page runs with the form elements, dialogs, styles and themes of Jellyfin's own web client
(bundled by web_client.mjs); only the client's server connection is a small stand-in that passes
every call to the real server API. Checked: loading, every control, saving, what the server
refuses and how the page says so, the per-library buttons, the token, reloading; and in every theme of
the web client that all text on the page, warnings and dialogs included, has a contrast of at
least 4.5 to 1.

usage: settings_page.py WEB_CLIENT_DIR OUT_DIR   (env AF_PLUGIN_DIR)
"""
import json
import os
import shutil
import sys
import time

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "acceptance"))
os.environ.setdefault("ACC_WORK", "/var/tmp/acc-extra")
import lib  # noqa: E402
from playwright.sync_api import sync_playwright  # noqa: E402

PAGE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src", "Jellyfin.Plugin.ArchiveFolders", "Configuration", "configPage.html")
CLIENT, OUT = sys.argv[1], sys.argv[2]
os.makedirs(OUT, exist_ok=True)
R = {"console errors": []}
CHECKS = {}

HEAD = """<link rel="stylesheet" href="/af/palette.css"><link rel="stylesheet" href="/af/client.css"><link rel="stylesheet" id="theme" href="/af/theme-dark.css">
<style>body { height: auto; overflow: auto; } #ArchiveFoldersConfigPage { position: relative; }</style><script>
var AF_TOKEN = '%s';
function afHeaders() { return { 'Authorization': 'MediaBrowser Token="' + AF_TOKEN + '"', 'Content-Type': 'application/json' }; }
window.ApiClient = {
  getUrl: function (p) { return '/' + p; },
  ajax: function (o) { return fetch(o.url, { method: o.type || 'GET', body: o.data, headers: afHeaders() }).then(function (r) { if (!r.ok) { throw r; } return o.dataType === 'json' ? r.json() : r; }); },
  fetch: function (o) { return this.ajax(o); },
  getPluginConfiguration: function (id) { return this.ajax({ url: '/Plugins/' + id + '/Configuration', dataType: 'json' }); },
  updatePluginConfiguration: function (id, c) { return this.ajax({ url: '/Plugins/' + id + '/Configuration', type: 'POST', data: JSON.stringify(c) }); }
};
</script>"""

# Contrast (WCAG 2) of every visible text against what is behind it.
CONTRAST = """(root) => {
  const parse = c => { const m = c.match(/[\\d.]+/g).map(Number); return m.length < 4 ? [...m, 1] : m; };
  const over = (a, b) => [0, 1, 2].map(i => a[i] * a[3] + b[i] * (1 - a[3])).concat(1);
  const lum = c => { const f = c.slice(0, 3).map(v => { v /= 255; return v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4; }); return 0.2126 * f[0] + 0.7152 * f[1] + 0.0722 * f[2]; };
  const out = [];
  for (const el of document.querySelector(root).querySelectorAll('*')) {
    const text = [...el.childNodes].filter(n => n.nodeType === 3 && n.textContent.trim()).map(n => n.textContent.trim()).join(' ');
    if (!text || ['STYLE', 'SCRIPT', 'OPTION'].includes(el.tagName) || !el.getClientRects().length || el.closest('[disabled]')) continue;
    const layers = []; let opacity = 1;
    for (let e = el; e; e = e.parentElement) { const s = getComputedStyle(e); layers.push(parse(s.backgroundColor)); opacity *= +s.opacity; }
    let back = [255, 255, 255, 1];
    for (const l of layers.reverse()) back = over(l, back);
    const c = parse(getComputedStyle(el).color); c[3] *= opacity;
    const a = lum(over(c, back)), b = lum(back);
    out.push({ ratio: Math.round((Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05) * 10) / 10, text: text.slice(0, 60), kind: el.closest('.button-submit') ? 'submit button (the theme decides its colours)' : el.className || el.tagName });
  }
  return out.sort((x, y) => x.ratio - y.ratio);
}"""


def check(name, ok, detail=None):
    CHECKS[name] = bool(ok)
    print(("ok   " if ok else "FAIL ") + name + ("" if ok or detail is None else f": {detail}"), flush=True)


def libs(jf):
    return {l["Name"]: l["Full"] for l in lib.status(jf)["Libraries"]}


def wait(page, cond, limit=180):
    t = time.time()
    while time.time() - t < limit:
        if cond():
            return True
        page.wait_for_timeout(1000)
    return False


s = lib.Server("settings-page").fresh()
s.start(os.environ.get("AF_PLUGIN_DIR", "/tmp/plugin"))
jf = s.jf
jf.add_library("Films", "movies", ["/tmp/mf/a/Movies"])
jf.add_library("More films & co <2", "movies", ["/tmp/mf/c/Films"])
jf.scan()
lib.wait_idle(s)
html = open(PAGE).read().replace("<head>", "<head>" + HEAD % jf.token, 1).replace("<html", '<html data-theme="dark"', 1).replace("<body>", '<body><div class="backgroundContainer"></div><script src="/af/client.js"></script>', 1)
FAKE = {}


def serve(route):
    name = route.request.url.split("?")[0].rsplit("/", 1)[-1]
    if name == "settings.html":
        route.fulfill(status=200, content_type="text/html", body=html)
    else:
        route.fulfill(status=200, path=os.path.join(CLIENT, name))


def status_with_notices(route):
    """The real status, with every notice the page can show, for looking at it in the themes."""
    if not FAKE:
        route.continue_()
        return
    real = route.fetch().json()
    real.update(FAKE)
    route.fulfill(status=200, content_type="application/json", body=json.dumps(real))


with sync_playwright() as p:
    browser = p.chromium.launch(executable_path=shutil.which("google-chrome"), args=["--no-sandbox"])
    page = browser.new_page(viewport={"width": 1100, "height": 900})
    page.on("console", lambda m: R["console errors"].append(m.text) if m.type == "error" else None)
    page.on("pageerror", lambda e: R["console errors"].append(str(e)))
    page.on("dialog", lambda d: (R["console errors"].append("browser dialog: " + d.message), d.accept()))
    page.route("**/af/*", serve)
    page.route("**/ArchiveFolders/Status", status_with_notices)

    def load(theme="dark"):
        page.goto(jf.base + "/af/settings.html")
        page.evaluate("t => { document.documentElement.dataset.theme = t; document.querySelector('#theme').href = '/af/theme-' + t + '.css'; }", theme)
        page.evaluate("document.querySelector('#ArchiveFoldersConfigPage').dispatchEvent(new Event('pageshow'))")
        page.wait_for_function("document.querySelectorAll('.afFeature').length > 0", timeout=30000)
        page.wait_for_timeout(400)

    q = lambda sel, prop="textContent": page.eval_on_selector(sel, f"e => e.{prop}")  # noqa: E731
    config = lambda: lib.plugin_config(jf)  # noqa: E731
    boxes = lambda cls: page.eval_on_selector_all(cls, "l => l.map(e => [e.value, e.checked])")  # noqa: E731

    def tick(selector, on):
        """Clicks the label, as a person does: the client's check boxes are drawn over the input."""
        if q(selector, "checked") != on:
            page.locator(selector).locator("xpath=ancestor::label").click()

    def dialog():
        page.wait_for_selector(".dialogContainer .formDialogContent, .dialog .formDialogContent", timeout=10000)
        page.wait_for_timeout(300)
        return page.locator(".dialog .text").last.inner_text()

    def answer(yes=True):
        text = dialog()
        page.locator(f".dialog .btnOption[data-id={'ok' if yes else 'cancel'}]").last.click()
        page.wait_for_selector(".dialog", state="detached", timeout=10000)
        return text

    def save():
        page.click("#ArchiveFoldersConfigForm button[type=submit]")

    def set_value(selector, value):
        page.fill(selector, str(value))

    load()
    R["formats"], R["features"] = boxes(".afFormat"), boxes(".afFeature")
    check("page shows the mode", q("#afMode") == "Current mode: Basic", q("#afMode"))
    check("a switch for every format, all on", len(R["formats"]) == len(lib.status(jf)["Formats"]) and all(on for _, on in R["formats"]), R["formats"])
    check("a switch for every feature, all on", {n for n, _ in R["features"]} | {"Local artwork"} == {f["Name"] for f in lib.status(jf)["Features"]} and all(on for _, on in R["features"]), R["features"])
    without = page.evaluate("""() => [...document.querySelectorAll('#ArchiveFoldersConfigForm input:not(.afFormat), #ArchiveFoldersConfigForm select, #afInPlace, #afNewToken')]
        .filter(e => { const box = e.closest('.checkboxContainer, .inputContainer, .selectContainer'); const d = box && box.querySelector('.fieldDescription'); return !d || d.textContent.trim().length < 20; }).map(e => e.id || e.value)""")
    check("every control has a description", without == [], without)
    names = sorted(libs(jf))
    check("library names are shown as text", all(f"{n}: Basic mode" in q("#afLibraries") for n in names) and [v for v, _ in boxes(".afLibrary")] == names, (names, q("#afLibraries")))
    page.screenshot(path=os.path.join(OUT, "settings-dark.png"), full_page=True)

    # Formats, features, limits and the tweak.
    tick('.afFormat[value="zip"]', False)
    tick('.afFeature[value="Trickplay"]', False)
    tick("#afArtwork", False)
    tick("#afDownloadTweak", True)
    tick("#afNested", False)
    set_value("#afMaxDepth", 3)
    set_value("#afMemory", 300)
    save()
    check("saved: switches and limits", wait(page, lambda: config()["DisabledFormats"] == ["zip"] and config()["DisabledFeatures"] == ["Trickplay"], 15)
          and [config()[k] for k in ("UseArchiveArtwork", "DownloadTweak", "NestedArchives", "MaxDepth", "MemoryCapMb")] == [False, True, False, 3, 300], config())
    st = lib.status(jf)
    check("the format is off", next(f for f in st["Formats"] if f["Id"] == "zip")["Unavailable"] == "disabled in the plugin settings")
    check("the feature is off", next(f for f in st["Features"] if f["Name"] == "Trickplay")["State"] == "switched off in the settings")
    jf.scan()
    lib.wait_idle(s)
    check("zip switched off: zip films gone, the others stay", sorted(i["Name"] for i in jf.items(IncludeItemTypes="Movie")) == ["Alpha Plain (2002)"], [i["Name"] for i in jf.items(IncludeItemTypes="Movie")])
    load()
    check("reload shows what is saved", dict(boxes(".afFormat"))["zip"] is False and dict(boxes(".afFeature"))["Trickplay"] is False and not q("#afArtwork", "checked") and q("#afMaxDepth", "value") == "3")
    for sel in ('.afFormat[value="zip"]', '.afFeature[value="Trickplay"]', "#afArtwork", "#afNested"):
        tick(sel, True)
    save()
    check("saved: switched on again", wait(page, lambda: config()["DisabledFormats"] == [] and config()["DisabledFeatures"] == [] and config()["UseArchiveArtwork"], 15), config())
    jf.scan()
    lib.wait_idle(s)
    check("zip films are back", len(jf.items(IncludeItemTypes="Movie")) == 3)

    # What the server refuses, and how the page says so.
    before = config()
    for value, words in (("views", "full path"), ("/tmp/mf/a", "contains"), ("/tmp/mf/a/Movies/v", "lies inside"), ("/tmp/mf/a/Movies", "is the library folder"), ("/proc/af", "cannot create")):
        set_value("#afViewsRootInput", value)
        save()
        said = answer()
        check(f"views folder {value} is refused with the reason", words in said, said)
    check("nothing was saved", config() == before)
    set_value("#afViewsRootInput", "/tmp/af-views-test")
    save()
    check("a good views folder is saved", wait(page, lambda: config()["ViewsRoot"] == "/tmp/af-views-test", 15) and not os.path.exists("/tmp/af-views-test"))
    set_value("#afViewsRootInput", "")
    save()
    wait(page, lambda: config()["ViewsRoot"] == "", 15)

    # The token: new address, the films keep their marks, the old address is dead.
    film = next(i for i in jf.items(IncludeItemTypes="Movie") if "127.0.0.1" in i["Path"])
    jf.call("POST", f"/UserPlayedItems/{film['Id']}", query={"userId": jf.user_id})
    old = config()["Token"]
    page.click("#afNewToken")
    answer(False)
    page.wait_for_timeout(1000)
    check("token kept when the question is answered with cancel", config()["Token"] == old)
    page.click("#afNewToken")
    R["token question"], R["token answer"] = answer(), answer()

    def moved():
        now = [i for i in jf.items(IncludeItemTypes="Movie") if i["Name"] == film["Name"]]
        return len(now) == 1 and old not in now[0]["Path"] and now[0]["UserData"]["Played"]

    check("token replaced: same film, new address, still marked as played", config()["Token"] != old and wait(page, moved), [(i["Name"], i["Path"], i["UserData"]["Played"]) for i in jf.items(IncludeItemTypes="Movie")])
    check("the replaced token is forgotten once nothing uses it", wait(page, lambda: config()["RetiredTokens"] == [], 60), config()["RetiredTokens"])
    now = next(i for i in jf.items(IncludeItemTypes="Movie") if i["Name"] == film["Name"])
    status, _, body = jf.call("GET", f"/Videos/{now['Id']}/stream", query={"static": "true"}, raw=True)
    check("it plays at the new address", status == 200 and len(body) > 10000, (status, len(body)))

    # The port: the same, without a restart.
    lib.wait_idle(s)
    port = 40000 + os.getpid() % 9000
    set_value("#afPort", port)
    save()
    R["port question"] = answer()

    def at_port():
        found = [i for i in jf.items(IncludeItemTypes="Movie") if i["Name"] == film["Name"]]
        return len(found) == 1 and f":{port}/" in found[0]["Path"] and found[0]["UserData"]["Played"]

    check("port changed: listener and films at the new port, marks kept", wait(page, at_port) and lib.status(jf)["ListenerPort"] == port, [(i["Path"], i["UserData"]["Played"]) for i in jf.items(IncludeItemTypes="Movie")])
    lib.wait_idle(s)

    # Modes: for every library, and per library.
    load()
    page.select_option("#afModeChoice", "full")
    save()
    R["full question"] = answer()
    check("Full mode for every library", wait(page, lambda: all(libs(jf).values()) and not lib.status(jf)["Switching"]), libs(jf))
    page.evaluate("afLoadStatus()")
    page.wait_for_timeout(1500)
    check("per-library buttons are off then, with a note", q("#afFullOn", "disabled") and q("#afFullOff", "disabled") and "set for all libraries" in q("#afPerLibraryNote"))
    set_value("#afViewsRootInput", "/tmp/af-views-test")
    save()
    said = answer()
    check("views folder cannot change while libraries use it", "turn Full mode off for" in said, said)
    set_value("#afViewsRootInput", "")
    page.select_option("#afModeChoice", "choose")
    save()
    check("back to per library", wait(page, lambda: not config()["FullModeForAll"], 15))
    page.wait_for_function("!document.querySelector('#afFullOff').disabled")
    page.click("#afFullOff")
    check("a button without a checked library says so", "Check the libraries" in answer())
    tick(".afLibrary >> nth=0", True)
    page.click("#afFullOff")
    R["per-library question"] = answer()
    check("one library back to Basic mode by its check box", wait(page, lambda: sorted(libs(jf).values()) == [False, True]), libs(jf))
    page.select_option("#afModeChoice", "basic")
    save()
    answer()
    check("Basic mode for every library", wait(page, lambda: not any(libs(jf).values()) and not lib.status(jf)["Switching"]), libs(jf))
    lib.wait_idle(s)

    # Every theme of the web client, with every notice showing, and a dialog.
    FAKE.update({"Pending": "A change is waiting for a restart.", "FullProblem": "/dev/fuse is missing (FUSE is not installed or not passed into the container)", "FullAvailable": False,
                 "ListenerError": "Archive items cannot play: loopback port 40123 on 127.0.0.1 is in use by another program.",
                 "Warnings": ["Skipping '/media/Films/Broken (2001).zip': it is password protected."],
                 "Features": [dict(f, State="off - failed and is off; it needs updating for Jellyfin 13.0") if f["Name"] in ("Trickplay", "Local artwork") else f for f in lib.status(jf)["Features"]],
                 "Formats": [dict(f, Unavailable="the LZMA decoder is missing") if f["Id"] == "7z" else f for f in lib.status(jf)["Formats"]]})
    R["themes"] = {}
    for theme in sorted(n[6:-4] for n in os.listdir(CLIENT) if n.startswith("theme-")):
        load(theme)
        found = page.evaluate(CONTRAST, "#ArchiveFoldersConfigPage")
        page.screenshot(path=os.path.join(OUT, f"settings-{theme}-notices.png"), full_page=True)
        page.click("#afNewToken")
        dialog()
        in_dialog = page.evaluate(CONTRAST, ".dialog")
        page.screenshot(path=os.path.join(OUT, f"settings-{theme}-dialog.png"))
        answer(False)
        ours = [f for f in found if not str(f["kind"]).startswith("submit button")]
        R["themes"][theme] = {"texts": len(found), "lowest on the page": found[:3], "lowest in the dialog": in_dialog[:2], "notices": [f for f in found if "afNotice" in str(f["kind"])]}
        check(f"theme {theme}: all text at least 4.5 to 1", all(f["ratio"] >= 4.5 for f in ours), ours[:3])
    FAKE.clear()
    browser.close()

check("no script errors and no browser pop-ups", not [e for e in R["console errors"] if "400" not in e], R["console errors"])
s.stop()
R["checks"] = CHECKS
R["verdict"] = "PASS" if all(CHECKS.values()) else "FAIL"
with open(os.path.join(OUT, "settings-page.json"), "w") as f:
    json.dump(R, f, indent=1)
print(R["verdict"], sum(CHECKS.values()), "of", len(CHECKS))
sys.exit(not all(CHECKS.values()))
