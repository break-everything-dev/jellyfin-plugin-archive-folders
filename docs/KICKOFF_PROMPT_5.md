# Kickoff prompt 5 (review findings)

The owner's side has now read the plugin's source: `ArchiveView.cs`,
`FuseMount.cs`, `CrashGuard.cs`, `ViewLink.cs` and `LoopbackServer.cs` in
full, the switching and uninstall parts of `FullModeService.cs`, the path
checks in `ArchiveService.cs`, the NFO and artwork writers, and every call
that deletes, writes, links, starts a process or changes a library. Much of
it is careful: deletions never touch file locations, clean-up is never
recursive outside the plugin's own folders, the crash guard passes paths as
arguments, the listener is bound, token-checked in constant time and
confined to library folders.

`docs/SPEC.md` has changed (R5.3, R7.3, T13, T22, the note on T6/T20). Read
it again in full, then work through this without waiting for input.

## Owner answers (record them in DECISIONS.md)
- **Question 8:** your reading is confirmed. No loss wins; the links stay
  (R5.3). T6 and T20 in Full mode accept them.
- **T13 memory:** accepted as a documented figure, no longer pass or fail.
  Keep measuring and reporting it the same way.

## Findings to fix, each with a test that fails before the fix
These come from reading the code, not from running it. Confirm each one
first; if a finding is wrong, show why and do not change the code for it.

1. **An archive can be opened for writing through a view.**
   `FuseMount.OpenFile` opens any path that `RealPathOf` returns with the
   caller's flags and never asks `ForWrite`. An archive ignored for a name
   collision, and `.par2`/`.sfv`/`.rev` files, are listed as ordinary files,
   so `open(O_WRONLY)`, `O_TRUNC` and `ftruncate` on the handle reach the
   real archive. `ForWrite` already classifies them correctly; the open path
   does not use it. This breaks R2.
2. **Symbolic links in the real folder vanish or break in a view.**
   `ListReal` and `ResolveReal` skip any file with a link target, so linked
   media files are not shown. A linked folder is listed, but `GetAttr`
   returns `lstat` of the link and there is no `readlink`, so it cannot be
   entered. A library built on links would lose content when switched to
   Full mode. Decide in an ADR how links are presented so the server sees
   what it sees in X, without letting a link reach an archive-owned file
   for writing.
3. **The views folder is a live, writable window onto the media inside the
   server's data folder.** While the server runs, anything running as the
   server's user that walks that folder reaches the real files: a recursive
   delete removes ordinary media, and a backup of the data folder copies the
   whole library. R7.3 now restricts views to the server: changes only from
   the server process, reads only from it and its children. Reuse the
   process identification you built for the listener. Also put a short
   plain-text notice in the parent of the views (outside any mount) saying
   what the folder is, and say in the user guide that it should be excluded
   from backups.
4. **Test hooks in shipped code.** `ARCHIVEFOLDERS_TEST_PEER_PID` widens who
   may use the listener, and `ARCHIVEFOLDERS_TEST_MISSING_TYPES` hides
   formats. Remove them from release builds or find another way to test.

## Smaller items
5. Test that play count, ratings, likes, chosen audio and subtitle streams
   and collection entries survive switching a library both ways.
6. Limit the FUSE worker threads per view to a small fixed number and
   report the thread count for 1, 10 and 40 views again.
7. Deleting an archive item from the server ends in HTTP 500. Compare with
   deleting a plain read-only file on a stock server; if a public API lets
   the plugin refuse more gracefully, use it, otherwise document it.
8. Say in the user guide, where a reader choosing a mode will see it, that
   Full mode needs x86-64 Linux.

## Then
Run the whole suite in both modes as the new official run, rewrite
`docs/REPORT.md` in the same form, package, and leave the test server
running in Full mode. End with a ten-line summary that starts with the
pass, fail and not-run counts for each mode.
