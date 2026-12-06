# Kickoff prompt

Read `CLAUDE.md`, `docs/SPEC.md` and `docs/RESEARCH_NOTES.md` in full, then
build the plugin they describe, working through the phases below without
waiting for input. Create a task list and keep `docs/STATUS.md` current.

## Phase 0 - Environment
- Confirm the sandbox: `dotnet --info`, `ffmpeg -version`, `sudo -n true`.
- Find the latest stable Jellyfin release and the matching NuGet package and
  target framework. Install that server in the sandbox (official repository
  or portable build from repo.jellyfin.org) together with jellyfin-ffmpeg.
- Install what the fixtures need (`rar`, anything else
  `scripts/make-fixtures.sh` reports as skipped) and run it until nothing
  mandatory is skipped.
- Fetch the third-party test archives for T15 into `/tmp` (check each
  project's licence first; record source, commit and licence in
  `docs/TEST_DATA.md`).
- Prove the baseline: start the server, create libraries from `plain/` with
  remote metadata off, scan, play one item through the API.
- Write `docs/ENVIRONMENT.md` with exact versions and how to recreate this.

## Phase 1 - Research and spike
- Clone `jellyfin/jellyfin` at the release tag and the plugin template. Read
  the scanner, resolvers, media source, probing and streaming code paths.
- Answer the open questions in `docs/RESEARCH_NOTES.md` with file and line
  references.
- Build the smallest possible prototype that proves the hardest part end to
  end with public APIs only: one stored zip and one deflated zip appear as
  folders, get probed, and direct-play with a mid-file range request, with
  nothing written to disk. Include one zip inside a zip.
- Write `docs/adr/0001-architecture.md`: options considered, evidence, the
  choice, how it satisfies R1, R2, R4 and R5, and its risks.
- Gate: if no option satisfies R1 together with R4, stop feature work,
  follow section 4 of the spec, and say so at the top of `docs/REPORT.md`.

## Phase 2 - Archive library
- Host-independent library: format detection by content and name, listing,
  random-access reads for stored entries, streamed decompression with
  in-memory seek points for compressed ones (no extraction to disk, R3.2 and
  R5.4), archives inside archives (R3.6), split sets read across piece
  boundaries (R3.7), limits for hostile input, per-format capability
  detection (R3.4). Unit tests against the fixtures, including `edge/`.

## Phase 3 - Jellyfin integration
- Implement the chosen architecture, the memory budget, the settings page
  with per-format status and the nested-archives switch, clean-up in `OnUninstalling`, and self-healing after an
  abrupt removal (R5.3).

## Phase 4 - Acceptance suite
- Implement `scripts/acceptance/run.sh` covering T1 to T12 from the spec
  against a freshly started server. Make it rerunnable and make each test
  print PASS or FAIL with the reason. Run it until it is green, fixing the
  plugin, never the tests.

## Phase 5 - Packaging
- Build the package and repository manifest into `dist/`. Verify install
  from the manifest URL and uninstall through the API on a clean server.
- Write the user README: install, supported formats, limits, disk and memory
  use, what to expect when seeking in compressed archives, how to remove the
  plugin.

## Phase 6 - Report
- Write `docs/REPORT.md`: the result of every acceptance test with the
  command output that proves it, measured start and seek times per format,
  every limitation and deviation, every blocker, every assumption made, and
  what the owner should check by hand in the web UI at
  http://localhost:8096.
- Leave the test server running with the archive libraries loaded.

When all phases are done, or you are blocked on every remaining item, stop
and print a ten-line summary that starts with the count of acceptance tests
passing and failing.
