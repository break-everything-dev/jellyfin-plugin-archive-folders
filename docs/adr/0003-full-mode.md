# ADR 0003: Full mode (FUSE view)

Date: 2026-12-07. Status: accepted; filesystem layer implemented and tested without a mount; the
mount layer is untested because the sandbox has no FUSE (`ls -l /dev/fuse`: no such file;
`command -v fusermount3`: nothing, checked 2026-12-07). Every Full-mode acceptance test is
therefore reported "not run" (spec T16).

## Context
Spec R7.3: with a usable FUSE, the plugin presents a read-only view in which every archive is a real
folder at a real path, so the server's own code does everything and R4 holds with no exceptions.
Constraints: one view per library folder, archives opened only when read with a bounded number
open, preferably in place, up before the first scan, removed on shutdown/disable/uninstall, the
unprivileged helper only, nothing extracted, and code outside the mount layer must not be
Linux-only (R1.4).

## Decision

### Two layers
1. `ArchiveFolders.Core/View/ArchiveView` (portable, no FUSE): `Stat`, `List`, `Open`,
   `ViewHandle.Read(offset, buffer)` over one real directory tree. Real files and folders pass
   through; the pieces of each usable archive set are replaced by one entry named after the set
   (folder, or file for single-file sets such as `x.mkv.gz` / `x.mkv.001`); broken sets (missing
   piece, encrypted, corrupt) are skipped whole with the same warnings as Basic mode; symlinks are
   never followed; `.` and `..` segments are refused. It reuses the archive library used by Basic
   mode, so formats, limits, warnings and settings are shared (R7.7).
   Tested without a mount against every fixture variant: every listing, length and byte range of
   the view equals the plain folder (`ArchiveViewTests`).
2. A thin mount layer in the plugin (Linux only): libfuse3's high-level API through `LibraryImport`
   (getattr, readdir, open, read, release, statfs; everything that writes returns `EROFS`), mount
   options `ro,auto_unmount,default_permissions,fsname=archivefolders`. Each callback is a direct
   call into `ArchiveView`.

### FUSE binding and licence
Own minimal P/Invoke binding to the system `libfuse.so.3` (LGPL-2.1, dynamically linked, not
bundled), rather than a third-party .NET binding (Tmds.Fuse, MIT, last release 2020, would have to be
bundled). Nothing third-party ships with the plugin (R6.5). If `libfuse.so.3` cannot be loaded, FUSE
counts as unusable and the plugin uses Basic mode with that reason (R7.1).

### One view per library folder, in place
For each library folder (`PathInfos` of every library) one view is mounted **over the folder
itself**, so no library setting changes. Before mounting, the plugin opens the folder
(`open(O_PATH|O_DIRECTORY)`) and the view reads the real tree through `/proc/self/fd/<fd>/...`,
which still reaches the files under the mount point. fuse3 mounts over non-empty directories by
default. Folders that contain no archive at mount time are still mounted, so archives added later
appear without a restart.

If `fusermount3` refuses a folder (it only mounts where the server's user may write, and the system
may restrict it), the plugin does nothing to that library and shows on its settings page and in the
log exactly what is needed: "make `<folder>` writable for the user Jellyfin runs as (for example
`chown jellyfin <folder>`), then restart Jellyfin". It never edits library settings (R7.3). A
separate-path view (`<data>/archive-views/<id>`) was rejected as the default because it would need
the administrator to change library paths, and items would move.

### Start-up ordering
Mounting happens in the plugin's hosted service `StartAsync`. Hosted services start before the
server's start-up tasks (`ApplicationHost.RunStartupTasksAsync`), which is when library validation
and the start-up scan run. Observed in Basic mode on 2026-12-07: the plugin's hosted service logged
"serving archive entries" at 00:09:36.690, the first library work at 00:09:43. Library folders added
while the server runs are mounted when the plugin sees the library change (`ILibraryManager` events)
before the scan of that library reaches them.

### Removal
- Shutdown: `StopAsync` unmounts every view (`fuse_unmount`, then `fuse_destroy`).
- Disable: the server calls no plugin hook; the view stays until the restart the server asks for,
  after which the plugin does not load and mounts nothing. The plugin's start-up also unmounts any
  stale view under a library folder (see crash).
- Uninstall: the `Uninstalling` hook unmounts immediately; the server's next scan then sees the
  real files and removes the archive items itself, as for any removed folder (R5.2, R5.3).
- Crash: `auto_unmount` makes `fusermount3` remove the mount when the process dies. If a dead
  mount is still found at start ("Transport endpoint is not connected"), the plugin runs
  `fusermount3 -u -z <folder>` before mounting again.

### Scan while the view is down
When a view is down, the folder shows the raw archives. The server then sees the archive items'
folders as gone and deletes them at the next scan (`Folder.ValidateChildren`); when the view comes
back, the items are re-created with the same ids (ids are a hash of type and path), but user data
follows the server's rules for removed items. The run must measure this (R7.3); with no FUSE in the
sandbox it is reported "not run", with the measurement plan: mount, mark items watched, stop the
view, scan, restart the view, scan, compare items and watch state.
Prevention through a public API: while a view that should be up is not, the plugin hides the raw
archive pieces in that folder from the server (`IResolverIgnoreRule`), so a scan sees a folder whose
children are unchanged-or-missing rather than new archive files; and it reports the failed mount as
an error, never switching to Basic mode (R7.2). Whether the server then keeps or removes the items
is part of the measurement above.

### Open-archive limits and memory
At most 32 archive sets open per view (least recently used closed first; an open file handle keeps
its archive alive until closed). The memory cap for decompression and seek points is shared by
all views and streams (default 256 MB), exactly as in Basic mode.

### SELinux and Docker
Docker: `--device /dev/fuse --cap-add SYS_ADMIN` (and `--security-opt apparmor:unconfined` on
AppArmor hosts); the mount is visible inside the container only, which is where the server runs.
SELinux: FUSE files are labelled `fusefs_t`; a confined server domain may need the boolean
`use_fusefs_home_dirs` or a policy allowing `fusefs_t` reads. These are documented for the user
(`docs/USER_GUIDE.md`); the plugin itself needs no root (R1.3).

## Consequences
- Full mode has no Basic-mode exceptions: download, direct play elsewhere, deletion and cleanup
  are the server's own.
- The mount layer has not run anywhere yet. Its correctness rests on the view tests and on the
  libfuse3 API contract; the first run with FUSE must execute every Full-mode test.
