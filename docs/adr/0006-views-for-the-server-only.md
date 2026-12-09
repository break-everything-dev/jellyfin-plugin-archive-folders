# ADR 0006 - Views answer the server only

Date: 2026-12-09. Status: accepted (kickoff 5, finding 3; R7.3 as the owner restated it).

## Problem
A separate view V lives inside the server's data folder. Up to 0.1.0.0 any process of the
server's user could use it while the server ran. A recursive delete of the data folder removed
ordinary media through V, and a backup of the data folder copied the whole library. The mounted
test `ServerOnlyTests` showed it before the change: a detached shell of the same user ran `ls`,
`cat`, `rm`, `rm -rf`, `mv`, `cp -r` and created a file through V, and `rm` deleted the real file
(`docs/review5/finding3-before.txt`). Other users were already shut out, because the mount has
no `allow_other`.

## Decision
- Every request that names a path checks the caller. These are lookup/getattr, readlink,
  readdir, open, create, and every change (mkdir, unlink, rmdir, rename, chmod, chown, utimens,
  truncate). The caller is the thread id in `fuse_context.pid`, mapped to its process and its
  parents through `/proc/<id>/status` (`ProcessTree`, Core). The listener's peer check uses the
  same reader.
  - **The server process (any thread):** everything.
  - **A descendant of the server (ffmpeg, ffprobe, anything they start):** lookups, listings and
    opens for reading. Every change and every open for writing is refused.
  - **The kernel itself (pid 0):** accepted.
  - **Anything else, or a process that cannot be found:** `EACCES`, plus a warning in the log at
    most once a minute per view, naming the process.
- Reads and writes on an open handle are not checked again: the open was. statfs is not
  checked (it shows only free space).
- The check reads `/proc` afresh on every request, with no cache, so a process id reused by
  another program is never mistaken for an old one. Measured cost: see the run 18 T11 rows (an
  archive-free library scanned through a view).
- The notice `views-README.txt` sits beside the view root, outside every mount (by default
  `<data>/archive-folders/views-README.txt`). It says what the folder is, that it takes no space,
  that only Jellyfin can open it while Jellyfin runs, and that it should be excluded from
  backups. It is removed with the views on uninstall. It is not put inside the view root, which
  T21 requires to hold only empty folders.

## Consequences and limits
- **Attributes from the kernel cache.** For up to the attribute timeout (1 s) after the server
  looked at a path, another process may still get `stat` (size, times) from the kernel's cache.
  Names, contents and changes always reach the view and are refused.
- **With the server stopped, V is a link to X** (ADR 0004 §5). A tool that follows links then
  reaches X. Most backup and delete tools do not follow links by default (`rm -r`, `rsync`
  without `-L`, `tar` without `-h`). The guide tells owners to exclude the folder.
- **In place (opt-in):** X itself is then the view, so while the server runs X answers only the
  server and its children. This is the lock the in-place warning already describes.
- **Root and other users** were already refused by the kernel (no `allow_other`).
