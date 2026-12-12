# Questions for the owner

1. **(2026-12-06) The Phase 1 gate failed: R4 cannot be met under R1** (`docs/BLOCKERS.md`). The
   kickoff says "stop feature work"; spec section 4 says "finish everything else". My reading, as the
   conservative one: no plugin features (they could only ship a product that knowingly breaks R4.2
   and R5.3), but finish the host-independent library, which is unblocked and useful for any future
   design. Would you rather relax R4/R5.3 to what the spike design can do (see the table in
   BLOCKERS.md) and have it built as a plugin, or pursue an upstream server change?
2. **(2026-12-06) Acceptance counts.** With no plugin, T1-T14 cannot run against a plugin and are
   counted as failing ("a test that cannot run counts as failing"). T15 ran at library level
   (the same code the plugin would use); I report it separately and do not count it as a pass.
3. **(2026-12-07) Basic mode: a loopback-only listener.** *Answered 2026-12-07: approved with conditions (DECISIONS.md).* R7.6 requires that archive items keep
   their IDs and watch state when the server's port or base URL changes, with no rescan. Item IDs
   are MD5(type + path) and are reassigned on every resolve (ResolverHelper.cs:36,76), so a path
   containing the server's port would change every ID on the next scan. My design (ADR 0002 §1)
   serves archive bytes from the plugin's own listener on `127.0.0.1:<stored port>` with a secret
   token, so paths never contain the server's port. Reading taken: R5.7 ("no network connections,
   no telemetry") forbids outbound connections and data leaving the host; a listener bound only to
   the loopback interface, reachable only by processes on the same machine and only with the token,
   does not breach it. If you read R5.7 as forbidding any socket, the alternative is the server's own
   endpoint plus a start-up rewrite, which loses watch state for items without provider IDs on the
   next scan after a port change (T18 would fail).

## 4. NFO and artwork inside archives vs R5.4 "no temporary files" (2026-12-07)
*Answered 2026-12-07: approved with conditions (DECISIONS.md).*
R7.4 requires NFO and local artwork for archive items in Basic mode. The server's NFO readers
(MediaBrowser.XbmcMetadata, not on NuGet) only read from a file path. The plugin therefore copies
the `.nfo` files of one item (text, capped at 1 MB each) into a private folder under the server's
temp directory, lets the server's own reader parse them, and deletes the folder immediately (same
call). Artwork files inside archives (poster.jpg...) are copied once into the item's own metadata
folder, which is exactly where the server puts its copy of any non-local image (it converts them on
save), and that folder is removed with the item.
Neither is media, and neither stays on disk beyond what the server itself keeps for images, but R5.4
literally says "no temporary files".
**Reading taken:** R5.4 is about media data and disk space ("writes no media data to disk at all:
no extraction, no cache, no temporary files"); a few kilobytes of NFO text that live for one call,
and the image copy the server would make anyway, are allowed. Both are listed in REPORT.md as
deviations to confirm. If the owner reads it literally, the alternative is a port of the server's
NFO parsers (about 1,600 lines of GPL code) reading from a stream, and artwork kept at its loopback
address with the duplicate-on-refresh problem solved another way.

## 5. The server itself logs the loopback token (2026-12-07)
*Answered 2026-12-07 (kickoff 3): option (a), now R5.7; logs are private (DECISIONS.md). Implemented and tested in R5.7-listener.*
The owner's condition for the listener says "the token is never logged". The plugin's own log lines
never contain it (redacted everywhere; tested in the suite as R5.7-listener). But the token is part
of every archive item's path, and Jellyfin 12.4 logs item paths itself: ffmpeg/ffprobe command
lines (MediaEncoder, TranscodeManager, TrickplayManager), chapter extraction and item removal, plus
the per-transcode FFmpeg logs. In acceptance run 5 the main server's log had 282 such lines, none
from the plugin. A plugin cannot change what the server logs without patching it (R1.2), and any
secret ffmpeg needs, whether in the URL or in a header, ends up in the logged command line.
**Reading taken:** the condition applies to what the plugin logs; the server's lines are reported,
not hidden. The exposure is limited: the listener accepts loopback connections only, so a leaked
token (for example from a pasted log) is useless off the machine. On the machine it lets another
local process read archive entries inside library folders, nothing else.
**Options if that is not acceptable:** (a) on Linux, accept connections only from the Jellyfin
process and its ffmpeg/ffprobe children (peer process found through /proc; no root needed), with the
token as a second factor; other platforms keep the token alone; (b) a per-start token, at the cost
of every archive item's id changing at each restart (breaks R7.6 watch state); not recommended.

## 6. T11's measuring method (2026-12-07)
*Answered 2026-12-07 (kickoff 3): warm-up discarded, five alternating pairs, medians, all samples reported; the suite uses it (T11 passes at +0.2% in run 12).*
T11 ("scan time with and without the plugin differs by less than 10%") does not specify the
method. The suite takes the best of 2 runs each, in the order without, with, without, with. In
full runs 7 and 9 the very first scan (without the plugin) took 14.1 s. Every other sample, with
or without the plugin, took 16.16-16.19 s, in those runs and in two solo T11 runs (all within
0.1%). Best-of-2 therefore picks one fast outlier as the baseline, and T11 fails at +14%.
**Reading taken:** the method stays as written, since I will not change a test after seeing it
fail, and T11 is reported as failing with all the samples. **Question:** may the suite use the
median of several alternating runs, or discard a warm-up scan?

## 7. Full mode views: what they cost the rest of the machine (2026-12-07)
*Answered 2026-12-09 (kickoff 4): separate views by default, in place an advanced opt-in (off); the plugin repoints libraries through the public API on the owner's action and back on off/disable/uninstall (R7.3).*
A view in place covers the library folder at its own path. While Jellyfin runs:
- that path is read-only, and only Jellyfin's user can see it. Without `allow_other`, which needs
  `user_allow_other` in /etc/fuse.conf (root), FUSE hides a mount from every other user, root
  included. Anything else that writes to the folder (a downloader, a sync tool, a person over
  SMB) sees the view instead of the real folder;
- the real folder is still there under the view, and nothing in it changes. When Jellyfin
  stops, it is back.

On read-only media fusermount3 will not mount in place (it needs write access to the mount point),
so the plugin offers a separate path and the owner points the library at it once. That step has to
be undone by hand on uninstall: the library would otherwise point at an empty folder, which loses
nothing because user data is kept by key (measured), but the library shows nothing until it is
repointed. That is a manual step, which R5.2 does not want.

**Conservative reading taken:** in place by default (R7.3), with the caveat above shown on the
settings page and in the user guide. The separate path is used only where in place is refused. No
setting changes /etc/fuse.conf. **Question:** is the in-place caveat acceptable, or should Full mode
always use separate paths (one manual step for every library, and one to undo)?

## 8. Full mode, plugin deleted by hand: R5.3 against R7.3 (2026-12-09)
R7.3 says that with the plugin's files deleted by hand, ordinary content MUST stay available at
the same paths and nothing may be lost. R5.3 says that in Full mode whatever the plugin left MUST
disappear on the next start or scan. Once a library is repointed to its view V, the only way to
keep its content at the same paths without plugin code is to leave something at V: the link to X
(ADR 0004 §5). And with no plugin code running, nothing can repoint the library back to X.
**Reading taken (conservative: no loss):** the link at V and the library pointing at it stay.
Ordinary items keep their ids and watch state; archive items go at the next scan, as R5.3 expects.
Reinstalling and uninstalling from the Dashboard repoints the libraries back and removes the views
folder (the Basic-mode remedy of R5.3, which also works here). T6/T20 in Full mode report the link
and the views folder as added paths; the test is not changed. **Question:** is that acceptable,
or should R5.3 win (content at V disappears and the owner repoints by hand)?

## 9. Kickoff 5 says SPEC.md changed, but it has not (2026-12-09)
Kickoff 5 says `docs/SPEC.md` has changed (R5.3, R7.3, T13, a new T22, the note on T6/T20). The
file in the repository and the copy in `/kit/docs/SPEC.md` are byte-identical to the version
committed with kickoff 4 (e37274d, sha256 0da8ee02...e2fc63). There is no T22, R5.3 still says
that in Full mode whatever the plugin left MUST disappear, and T13 still has a memory criterion.
**Reading taken (conservative):** the SPEC file is the contract and I may not edit it, so the
official run is graded against it as it stands: T6/T20 Full (deleted by hand) and T13 memory stay
pass/fail rows. The report shows next to them what the result is under the owner's answers in
kickoff 5 (links accepted, T13 memory a documented figure). The code changes the kickoff asks for
(R7.3 restriction to the server, links, write checks) are made anyway; R7.3's restriction is tested
by a new extra row, not as "T22", whose text I do not have. **Question:** please commit the
changed SPEC.md; the run can then be re-graded without re-running.
**Answered 2026-12-11:** the owner put the changed SPEC.md in place (sha256 96003d27...41fc, with
T22, the new R5.3, R7.3 and T13 text) together with `docs/KICKOFF_PROMPT_5_CORRECTION.md`. The
official run is graded against that file. The temporary extra row "R7.3-server-only" is replaced
by T22.
