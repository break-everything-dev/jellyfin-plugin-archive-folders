# Extra tests

Tests added since 0.1.1, beside the acceptance suite. They reuse its helpers
(`scripts/acceptance/jf.py`, `lib.py`, `dump.py`, `checks.py`) and its throwaway servers
(`scripts/acceptance/server.sh`, port 8096, so never run two at once or beside the suite).
Results are in `docs/REPORT_0.1.1.md` with `docs/review-0.1.1/`, and in `docs/REPORT_0.1.2.md` with
`docs/review-0.1.2/`.

| Script | What it checks |
|---|---|
| `make_media_types.py [DIR]` | Builds the fixtures (default `/tmp/mt`): every library type (Movies, Shows, Music, MusicVideos, HomeVideos, Books, Mixed) with other containers, external subtitles and audio, versions, parts, extras, theme media, embedded covers, lyrics, multi-disc albums, photos with EXIF, epub/PDF/comic, audiobooks; each as `plain/`, `archived/zip-store/` and `archived/tar-gz/`. |
| `media_types.py <Basic\|Full> OUT.json` | Each archive library against its plain twin on one server: the suite's normalised dump (T2), then what clients fetch: direct-play bytes, a transcode, photos' images, downloads, lyrics, external subtitles, theme media, extras, trailers. `AF_DOWNLOAD_TWEAK=1` turns the download tweak on. |
| `photo_viewer.py` | Opens every photo the way Jellyfin web 12.4's viewer does (`slideshow.js`, `getImgUrl`), in Basic mode with the tweak off and on, with downloading off for the user, and in Full mode. |
| `downloads.py PLUGIN_DIR` | With the download tweak on: every archived item's Download gives the original bytes (whole and a range); permissions (no download right, no library access, no login) answer as for plain files. |
| `folders.py OUT.json` | Full mode with several folders per library, one folder in two libraries, nested library folders, in place. |
| `settings_page.py WEB_CLIENT_DIR OUT_DIR` | The plugin's settings page in headless Chrome against a real server, with the form elements, dialogs and themes of Jellyfin's own web client: every control, saving, what the server refuses and how the page says so, the token, the port, the per-library buttons, reload; and the contrast of all text in every theme. Needs Playwright, Chrome and the output of `web_client.mjs`. |
| `web_client.mjs WEB_CHECKOUT OUT_DIR` | Bundles those parts from a jellyfin-web 12.4 checkout (its first lines say how). |
| `release_checks.py DIST OUT.json` | Install through a repository manifest (logo included), the tweak off by default / on / off, and "Mode for all libraries" (libraries and folders added later, back to per library, Basic for every library with a partly switched library). |
| `hostile_names.py <Basic\|Full> OUT.json` | Names with quotes, backslashes, control characters, `%`, `#` and `?`, some made to look like ffprobe and ffmpeg options: every film equals its plain twin and no option is taken. |
| `leaving.py OUT.json [part ...]` | A library folder that is away (missing, or an empty mount point) while Full mode is turned off, Basic mode is forced, the plugin is disabled or uninstalled, or a scan runs: no folder, item or watch state is lost. Library covers at uninstall. The server killed in Full mode, at rest and while it reads through its views: the links are back, and the process and its port are gone. |
| `power_cut.py OUT.json [part ...]` | The power goes out in the middle of everything the plugin does (the file system is shut down without a flush, all processes killed), or the server is restarted there; after one start, untouched, every film is there once, plays and has its marks. Drives that come up after the server. Needs root and a loop device. |
| `settings_checks.py OUT.json` | What the configuration API refuses, a settings file with a bad port or views folder, and which folders uninstalling removes. |
| `upgrade.py OLD NEW OUT.json` | An older version replaced by a newer one: same items, watch state, settings and modes. |

Environment variables: `AF_PLUGIN_DIR` (an unpacked plugin folder), plus the suite's own
(`ACC_WORK`, `FFMPEG`, `JF_PASSWORD_FILE`). Every script ends with, or is followed by,
`scripts/treeguard.py verify` on the fixtures it used.
