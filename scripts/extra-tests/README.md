# Extra tests (0.1.1)

Tests added for 0.1.1, beside the acceptance suite. They reuse its helpers
(`scripts/acceptance/jf.py`, `lib.py`, `dump.py`, `checks.py`) and its throwaway servers
(`scripts/acceptance/server.sh`, port 8096, so never run two at once or beside the suite).
Results are in `docs/REPORT_0.1.1.md` and `docs/review-0.1.1/`.

| Script | What it checks |
|---|---|
| `make_media_types.py [DIR]` | Builds the fixtures (default `/tmp/mt`): every library type (Movies, Shows, Music, MusicVideos, HomeVideos, Books, Mixed) with other containers, external subtitles and audio, versions, parts, extras, theme media, embedded covers, lyrics, multi-disc albums, photos with EXIF, epub/PDF/comic, audiobooks; each as `plain/`, `archived/zip-store/` and `archived/tar-gz/`. |
| `media_types.py <Basic\|Full> OUT.json` | Each archive library against its plain twin on one server: the suite's normalised dump (T2), then what clients fetch: direct-play bytes, a transcode, photos' images, downloads, lyrics, external subtitles, theme media, extras, trailers. `AF_DOWNLOAD_TWEAK=1` turns the download tweak on. |
| `photo_viewer.py` | Opens every photo the way Jellyfin web 12.4's viewer does (`slideshow.js`, `getImgUrl`), in Basic mode with the tweak off and on, with downloading off for the user, and in Full mode. |
| `downloads.py PLUGIN_DIR` | With the download tweak on: every archived item's Download gives the original bytes (whole and a range); permissions (no download right, no library access, no login) answer as for plain files. |
| `folders.py OUT.json` | Full mode with several folders per library, one folder in two libraries, nested library folders, in place. |
| `settings_page.py OUT.json` | The plugin's settings page in headless Chrome against a real server, with a stand-in for the web client's `ApiClient` and `Dashboard`: load, the mode choice, the tweak, saving, the per-library buttons, reload. Needs Playwright and Chrome. |
| `release_checks.py DIST OUT.json` | Install through a repository manifest (logo included), the tweak off by default / on / off, and "Mode for all libraries" (libraries and folders added later, back to per library, Basic for every library with a partly switched library). |

Environment variables: `AF_PLUGIN_DIR` (an unpacked plugin folder), plus the suite's own
(`ACC_WORK`, `FFMPEG`, `JF_PASSWORD_FILE`). Every script ends with, or is followed by,
`scripts/treeguard.py verify` on the fixtures it used.
