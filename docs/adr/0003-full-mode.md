# ADR 0003: Full mode (FUSE view)

Date: 2026-12-07; revised the same day once the sandbox had FUSE (kickoff 3). Status: accepted,
implemented, and run: fuse3 3.14 in the sandbox; acceptance results in docs/REPORT.md. The first
version could never have mounted anything; see "FUSE binding" below.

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
   (getattr, readdir, open, read, release; everything else is left unset, so writes fail with
   `EROFS`/`ENOSYS` on a read-only mount). Mount options
   `ro,auto_unmount,auto_cache,default_permissions,fsname=archivefolders,subtype=archivefolders`.
   Requests are served by `fuse_loop_mt_31` (several threads: a slow seek in a compressed entry
   does not block other reads); open files are kept in a table keyed by `fuse_file_info.fh`.
   Each callback is a direct call into `ArchiveView`.

### FUSE binding and licence
Own minimal P/Invoke binding to the system's libfuse 3 (LGPL-2.1, dynamically linked, not bundled),
rather than a third-party .NET binding (Tmds.Fuse, MIT, last release 2020, would have to be
bundled). Nothing third-party ships with the plugin (R6.5). The library's soname is
`libfuse3.so.3`. The first version loaded `libfuse.so.3`, which no distribution ships, so Full
mode could never have started; it was found and fixed on the first run with FUSE. If the library
cannot be loaded, or `/dev/fuse` or `fusermount3` is missing, FUSE counts as unusable and the
plugin uses Basic mode with that reason (R7.1).

### One view per library folder, in place
For each library folder (`PathInfos` of every library) one view is mounted **over the folder
itself**, so no library setting changes. Before mounting, the plugin opens the folder
(`open(O_PATH|O_DIRECTORY)`) and the view reads the real tree through `/proc/self/fd/<fd>/...`,
which still reaches the files under the mount point. fuse3 mounts over non-empty directories by
default. Folders that contain no archive at mount time are still mounted, so archives added later
appear without a restart.

`fusermount3` mounts only where the server's user has write access (`access(W_OK)`), so a folder
on read-only media cannot get a view in place. For such a folder the plugin mounts a separate view
at `<data>/archive-folders/views/<name>-<hash>`. The settings page shows that path with the one
exact one-time step R7.3 allows: point the library at it. The plugin never edits library settings
itself. The mapping is kept in the plugin's configuration (`FullModeViews`), so the view is
mounted again at every start. Undoing that step on uninstall is manual (SPEC_QUESTIONS 7).

Cost of a view in place (reported, SPEC_QUESTIONS 7): without `allow_other`, which needs root to
enable in /etc/fuse.conf, only the server's user sees the mount. While the server runs, every
other user and program sees the mount point at that path, not the real folder. The real folder
is untouched underneath.

Changes to the real folder do not show through the view as inotify events. The plugin watches the
real folder (through the O_PATH descriptor) and reports changes to
`ILibraryMonitor.ReportFileSystemChanged`, only for libraries with real-time monitoring on.

### Start-up ordering
Mounting happens in the plugin's hosted service `StartAsync`. Hosted services start before the
server's start-up tasks (`ApplicationHost.RunStartupTasksAsync`), which is when library validation
and the start-up scan run. Observed in Basic mode on 2026-12-07: the plugin's hosted service logged
"serving archive entries" at 00:09:36.690, the first library work at 00:09:43. Library folders added
while the server runs are mounted when the plugin sees the library change (`ILibraryManager` events)
before the scan of that library reaches them.

### Removal
- Shutdown: `StopAsync` unmounts every view (`fuse_exit`, `fuse_unmount`, then `fuse_destroy`).
- Disable: the server calls no plugin hook. A 30 s timer sees the plugin's status change to
  Disabled and unmounts everything (suite row R7.3-views-lifecycle).
- Uninstall: the `Uninstalling` hook unmounts immediately and removes the empty separate-view
  folders. The server's next scan sees the real files and removes the archive items itself, as
  for any removed folder (R5.2, R5.3).
- Crash: `auto_unmount` does not work in fuse3 3.14 without `allow_other`. fusermount3 checks the
  dead mount as root, gets EACCES and keeps it; fixed upstream later. The plugin therefore starts
  one watchdog per view: `/bin/sh` that polls the server's pid every 2 s and runs
  `fusermount3 -u -z` when it is gone. Measured after `kill -9`: no mounts within 4 s. A dead
  mount still found at start is removed the same way before mounting again, but only if
  /proc/self/mountinfo says it is this plugin's (`fuse.archivefolders`).

### Scan while the view is down
Measured (DECISIONS 2026-12-07; suite row `view-down`). FUSE was made unavailable, so the folder
showed the raw archives. One scan removed the archive items. Views back, one scan: the same items
returned with the same ids (a hash of type and path), dates added, played state, resume position
and favourites, because the server keeps user data by key. Playlist entries are checked by the
suite row. A view that dies while mounted (ENOTCONN) makes listing throw an IOException, and the
server then removes nothing.

Measured loss: playlist entries of the removed items do not come back. Prevention through a
public API: on `TaskExecuting` for the library scan (raised after the task's cancellation token
exists), if a library folder's view is down, the plugin cancels the scan with `ITaskManager.Cancel`
and logs why. Measured: the scan is cancelled and nothing changes. Cost: no library scan runs
while FUSE is broken in Full mode. A failed mount is an error on the settings page and in the log;
the plugin never switches to Basic mode on its own (R7.2).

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
  are the server's own. No listener runs in Full mode.
- In-place views hide the real folder from other users while the server runs; read-only media
  needs a one-time library change, and undoing it on uninstall is manual.
- One extra `/bin/sh` process per view while the server runs (the crash guard).
