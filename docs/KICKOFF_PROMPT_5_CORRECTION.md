# Correction to kickoff prompt 5 (read before going further)

An independent review of prompt 5 and the spec confirmed all four findings
in your code, and found that parts of what you were told were wrong or
unclear. That is the owner's side's error, not yours. `docs/SPEC.md` has
changed again: re-read R2.2, R7.3 and T22, and the note on T6/T20. Where
this file and prompt 5 differ, this file wins. Record it in DECISIONS.md.
If you have already built any of item 3, check it against this before
keeping it.

## Order of work
Do item 1 and its test (T22 a) first, and see that test fail, before any
caller check exists. Once outside processes are refused, an outside test
can no longer show that item 1 was fixed.

## Item 1 (open for writing): additions
- `O_RDONLY|O_TRUNC` truncates on Linux. Treat write access, O_TRUNC,
  O_APPEND and O_CREAT all as a change. Do not refuse read-only opens.
- Recovery and checksum files are now archive-owned only when their folder
  holds an archive (R7.3). A plain folder holding an `.sfv` must stay
  deletable from the server; today unlink is refused and rmdir then fails.
  Make `HoldsArchives` agree with the same rule.
- Update ADR 0004 section 3 to match.

## Item 2 (links): what is required
R7.3 now states the outcome, not the mechanism: same items, playback and
metadata through V as through X for links to files and folders, relative
and absolute, pointing inside or outside X; delete and rename act on the
link; broken links and loops behave as in X; no link makes an archive-owned
file writable. Choose the mechanism in an ADR. Note that `ResolveReal`
already follows a folder link inside the daemon, which becomes reachable
once links work.

## Item 3 (a view is for the server only): replace the instruction
**Do not reuse the listener's lookup unchanged.** It identifies a socket
peer, accepts only direct children with a known executable, scans all of
/proc, and lets unknown peers through. All four are wrong here.
- FUSE reports the calling **thread** id (offset 16 of `fuse_context`), not
  the process id. Comparing it with `Environment.ProcessId` would refuse
  almost every request the server makes, because its I/O runs on pool
  threads.
- Release and forget arrive with no caller. Flush arrives from whichever
  thread closes, which can be a child. Readahead can arrive after its
  thread has gone.
- So check **only** in open, create and the path-based changes (unlink,
  rmdir, mkdir, rename, truncate by path, chmod, chown, utimens). **Never**
  in read, write, flush, fsync, release, or truncate/getattr on a handle,
  and **not** in the shared `Guard` wrapper, which every handler uses.
- Do not restrict lookup, getattr, readdir or statfs.
- Allow reads from any descendant of the server, not only direct children.
- Before building it, verify these facts by experiment and record the
  result: log the reported id beside the server's process id in open, read,
  flush and release for a server request, an ffmpeg run, `cat` from a
  shell, and a process in another pid namespace.
- The exact rule is the five numbered points in R7.3.

**No notice file.** Prompt 5 asked for a plain-text notice beside the
views. Drop it: it conflicts with "the view root holds only empty folders".
Say it in the user guide instead: what the views folder is, that it should
be excluded from backups, and that while a view is down its path is a plain
link to the real folder with none of this protection.

## Item 4 (test switches): one binary
Remove both environment-variable switches outright. Do not compile them
out of release builds only: the binary the suite tests must be the binary
that is packaged. Find another way to test (a real child process as the
peer; a server copy without the library for missing formats). Add no new
switch for T22.

## New item 9: names differing only in case
`SplitSetDetector.Layout` builds a dictionary of file names with a
case-insensitive comparer, which throws when a folder holds `Folder.jpg`
and `folder.jpg`. In Full mode `Guard` turns that into "no such file" with
no log line, so the whole folder disappears from the view; in Basic mode it
escapes the catch in `ArchiveService`. Collisions are also tested
case-insensitively, so `Movie.zip` loses to a folder `movie` on Linux.
Confirm with a failing test, then fix (T22 d). Names that differ only in
case are different files.

## Item 6 (FUSE threads)
Limit worker threads per view only where the installed libfuse supports
it, and keep enough workers that a slow seek in a compressed archive cannot
stall a library scan. Report the numbers either way.
