# Status

Last updated: 2026-12-06 (session 1)

## Phase
Phase 0 (environment) and Phase 1 (research) in progress.

## Task list
- [x] P0 Confirm sandbox (dotnet 10.0.404 / runtime 10.0.15, ffmpeg 5.1.9 system, sudo ok)
- [x] P0 Latest stable Jellyfin = v12.4 (tag 83d0d0e7), NuGet Jellyfin.Controller 12.4.0, net10.0
- [ ] P0 Install server 12.4 + jellyfin-web 12.4 + jellyfin-ffmpeg 8 (mirrors blocked -> build from source / GitHub release)
- [ ] P0 Fixtures: scripts/make-fixtures.sh until nothing mandatory skipped
- [ ] P0 T15 third-party archives into /tmp, licences in docs/TEST_DATA.md
- [ ] P0 Baseline: server up on :8096, plain/ libraries, scan, play one item
- [ ] P0 docs/ENVIRONMENT.md
- [ ] P1 Answer RESEARCH_NOTES open questions with file:line refs (docs/RESEARCH_ANSWERS.md)
- [ ] P1 Spike: stored + deflated zip + zip-in-zip as folders, probed, direct play with range
- [ ] P1 ADR 0001 + gate decision
- [ ] P2..P6 per docs/KICKOFF_PROMPT.md (scope depends on the gate)

## In doubt
- Source reading (see docs/RESEARCH_ANSWERS.md once written) strongly suggests R4 (indistinguishable)
  cannot be met with public APIs only: Jellyfin 12.4 binds "local item" to "bytes at a real path".
  To be confirmed by the spike before the gate decision.

## Where things are
- Server source: /tmp/src/jellyfin (v12.4), web: /tmp/src/jellyfin-web, template: /tmp/src/template
- Fixtures: /tmp/jf-fixtures
