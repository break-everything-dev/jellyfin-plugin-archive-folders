# ADR 0006 - Views answer the server only

Date: 2026-12-09, reworked 2026-12-11. Status: accepted (kickoff 5 finding 3 and its correction; R7.3 points 1-5).

## Problem
A separate view V lives inside the server's data folder. Up to 0.1.0.0 any process of the
server's user could use it while the server ran. A recursive delete of the data folder removed
ordinary media through V, and a backup of the data folder copied the whole library. The mounted
test `ServerOnlyTests` showed it before the change: a detached shell of the same user ran `ls`,
`cat`, `rm`, `rm -rf`, `mv`, `cp -r` and created a file through V, and `rm` deleted the real file
(`docs/review5/finding3-before.txt`). Other users were already shut out, because the mount has
no `allow_other`.

## Decision (reworked 2026-12-11 for the kickoff 5 correction; R7.3 points 1-5)
The first version (commit 8941b69) checked every request that names a path, including lookups,
listings and readlink, accepted a caller reported as 0 as "the kernel", and wrote a notice file
beside the views. The correction and the new R7.3 replace that:

- **Facts measured first** (`scripts/experiments/fuse_caller.c`, `docs/review5/item3-fuse-caller.txt`):
  FUSE reports the calling *thread*; ffmpeg's reads come from its demuxer thread, not its main
  thread; release always reports 0; flush reports whichever process closes, a forked child
  included; a caller in a pid namespace the daemon cannot see is reported as 0 for open and read
  too. So 0 is not the kernel, and handles cannot be checked again.
- **Where the check runs:** only in open, create and the path-based changes (unlink, rmdir, mkdir,
  rename, truncate by path, chmod, chown, utimens). Never in the shared `Guard` wrapper, never in
  read, write, flush, fsync, release, or truncate/getattr on a handle, and never in lookup,
  getattr, readdir, readlink or statfs.
- **Who passes:**
  - a change (including an open with write access, `O_TRUNC`, `O_APPEND` or `O_CREAT`): a thread
    of the server process only;
  - an open for reading: the server or any process descended from it (ffmpeg, ffprobe, a wrapper,
    at any depth);
  - anything else, a caller reported as 0, or one whose status or ancestry cannot be read: `EACCES`,
    with a warning at most once a minute per view.
- **How:** `ProcessTree.RelationTo` (Core). A server thread is recognised by one lookup of
  `/proc/<server>/task/<id>`, with no scan of /proc and no parsing. Any other id is mapped to its
  process through `/proc/<id>/status` (which works for thread ids) and its `PPid` chain is followed
  up to the server or the top. Nothing is cached, so a reused id is never mistaken for an old one.
  This is not the listener's peer lookup (which scans /proc for a socket's owner, accepts only
  direct children with known executables, and lets unknown peers through); only the status
  reader is shared.
- **Host check:** at start-up the plugin starts one `/bin/sh` child and checks that it is seen as a
  descendant and that the server's own task folder is visible. If not, Full mode is reported as
  unavailable on the settings page with the reason, instead of serving views nothing could play
  from.
- **No notice file.** It would break "the view root holds only empty folders". The user guide says
  what the views folder is, that it must be excluded from backups, and that while a view is down
  its path is a plain link to the real folder with none of this protection.

## Consequences and limits
- **Looking is open to everyone of the server's user.** Another program can list a view and
  `stat` its files (names, sizes, times) but cannot open, change or copy one. A recursive copy
  recreates the empty folder tree and nothing else.
- **With the server stopped, V is a link to X** (ADR 0004 §5). A tool that follows links then
  reaches X. Most backup and delete tools do not follow links by default (`rm -r`, `rsync`
  without `-L`, `tar` without `-h`). The guide tells owners to exclude the folder.
- **In place (opt-in):** X itself is then the view, so while the server runs X answers only the
  server and its children. This is the lock the in-place warning already describes.
- **Root and other users** were already refused by the kernel (no `allow_other`).
