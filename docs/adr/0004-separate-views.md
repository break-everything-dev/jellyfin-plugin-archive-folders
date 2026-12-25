# ADR 0004: Full mode with separate views

Date: 2026-12-08 (round 4). Status: accepted. Supersedes the "in place" part of ADR 0003; the
FUSE binding, the portable `ArchiveView`, start-up ordering, open-archive limits and memory in ADR
0003 stand. Measurements: `docs/bench/2026-12-08-*` (scripts in `scripts/experiments/`).

## Context
Question 7 is settled (SPEC R7.1-R7.3, 2026-12-08):
- Out of the box the plugin is in Basic mode and changes no setting.
- The administrator turns Full mode on for all libraries or chosen ones.
- Each library folder X then gets a view at its own path V, and the plugin repoints the library
  from X to V through the public API. It repoints back when Full mode is turned off, on uninstall
  and on disable.
- X is never covered or locked. Ordinary files pass through V for reading and writing; archives
  are read-only.
- V never moves in normal operation, takes no disk space, and keeps ordinary content available
  when it is not mounted.
- In place (the view on top of X) becomes an advanced opt-in, off by default.

## 1. View root and view names

**Root:** `<server data>/archive-folders/views`, where `<server data>` is the server's own data
folder (`IServerApplicationPaths.DataPath`, e.g. `/var/lib/jellyfin/data`). It is outside the
plugin's versioned folder (`plugins/Archive Folders_<version>`), so an upgrade never touches it.
It is stable for three reasons:
- **It survives what the spec lists:** restarts, reboots, container restarts (the data folder is
  the server's persistent volume), plugin upgrades and port changes. None of these change the data
  folder.
- **The server stores it portably.** Library locations under the data folder are saved as
  `%AppDataPath%/...` (`LibraryManager.CreateShortcut` → `ReverseVirtualPath`).
- **Item ids under it are portable.** `GetNewItemId` hashes paths below the program-data folder
  relative to it (`LibraryManager.GetNewItemIdInternal`), so ids under the root do not depend on
  where the data folder is.

An advanced setting can change the root while no library is in Full mode; the server checks the
folder (0.1.2.0). A changed root moves every view, so items are re-created once. Nobody is expected to touch it. There is no relocation feature.

**Name:** `<12 hex of SHA-256 of X>/<last segment of X>`, assigned when Full mode is first turned
on for X, stored in the plugin's configuration (`FullModeViews`: name ↔ X), and never recomputed
from anything that can change:
- The last segment is the real folder's name, so the server shows the library location under a
  familiar name.
- It also keeps the library's shortcut file name (`<name>.mblink`) the same as for X.
- The hash keeps two folders with the same name apart.

Because the name is a function of X, turning Full mode off and on again gives the same V, so the
same item ids, and the server's own user-data keys reattach watch state. A real folder moved
somewhere else is a new X: a new name, a new view, a rescan. That is what the server does without
the plugin.

## 2. Switching (repointing) and what the server does

Public calls: `ILibraryManager.AddMediaPath` / `RemoveMediaPath` (the Dashboard uses the same),
`Folder.ValidateChildren`, `IUserDataManager.GetUserData` / `SaveUserData`, and
`ILibraryManager.RerouteLinkedChildReferencesAsync` (playlists and collections).

**Measured without the plugin** (`scripts/experiments/repoint.py`, plain fixtures, library
repointed X → V where V is a link to X; `docs/bench/2026-12-08-repoint-no-plugin.json`):
- **Ids:** every item gets a new id. Item ids are MD5(type + path), assigned by the server after
  any resolver (`ResolverHelper.SetInitialItemValues`), so no plugin can keep them.
- **Watch state:** played, favourite and resume position are lost. Without online ids the
  user-data key is the item id.
- **Playlists:** entries are lost.
- **Images and trickplay** are made again. `DateCreated` is kept (it comes from the file).
- **Cost:** the scan after a repoint costs about as much as a first scan
  (`docs/bench/2026-12-08-repoint-scan-cost.txt`).

  | Films | First scan | Rescan, unchanged | Repoint + scan |
  |---|---|---|---|
  | 300 | 35 s | 8 s | 31 s |
  | 1000 | 102 s | 9 s | 88 s |

  Every item is probed again. These tiny films have no trickplay; real films would add image and
  trickplay time as on a first scan.

**Carrying identity.** I looked for a public way to keep item identity:
- **Not possible:** the id is fixed by the path, and the scan re-creates items under V.
- **In principle possible, not taken:** pre-creating the new items before the scan with copied
  media streams, chapters, images, trickplay, people and provider ids (`ILibraryManager.CreateItems`
  and the repositories), so the scan finds them unchanged and probes nothing. It would have to
  reproduce, through ~10 public interfaces, records the server normally writes itself:
  ancestors, item values, people, attachments, image files in id-named folders, trickplay rows.
  Any record missed would be a silent difference from a plain folder (R4.2). The cost it saves is
  one scan, once, on request, with a warning. Correctness was chosen. If one wants
  it, it can be added later without changing anything else here.
- **Taken: what users care about is carried.** The switch is done in two phases, so that old and
  new items exist at the same time:
  1. Add V to the library beside X and validate that library only. New items appear under V.
     The library shows both sets for the length of one scan.
  2. For every item under X, find the item of the same type at the same relative path under V.
     For archive items in Basic mode, the relative path is the archive's folder path plus the
     names inside it. Copy every user's user data (played, play count, position, favourite,
     rating, last played, chosen audio and subtitle streams) with `SaveUserData`. Reroute
     playlist and collection entries with `RerouteLinkedChildReferencesAsync`. Both items must
     exist, because the linked-children table has a foreign key to the child.
  3. Remove X from the library and validate it again. The old items go, through the server's
     own deletion.

  Switching back is the same with X and V swapped. In Basic mode the archives under X become
  Basic items again.

**When it happens:**
- On the administrator's action on the settings page, after the R7.2 warning.
- Back again when the administrator turns Full mode off, on uninstall (inside the uninstall hook, before
  the views go), and on disable (when the plugin notices it, as in ADR 0003).
- If X cannot be read at that moment (missing, or empty while the library has items from it), the
  library keeps V with its items, and the link to X stands there once the plugin is gone
  (0.1.2.0, DECISIONS 2026-12-24). The library only ever loses V after it has X.
- The plugin never switches a library on its own. A library added later stays in Basic mode until
  the administrator turns Full mode on for it.
- After a disable, Full mode stays chosen in the configuration. When the plugin is enabled again
  and starts, it switches the libraries back to their views. Enabling is the administrator's action, and
  it restores the state the administrator chose; the settings page says so before a disable takes effect.

## 3. Pass-through and the archive-owned rule

The view at V shows X. For the server, an ordinary file or folder behaves in V exactly as in X:
- read, write, create, truncate, delete, rename, mkdir, rmdir, chmod and set times pass through to
  the same path in X, with the same attributes (owner, mode, times) as X reports;
- deleting an item from the server and saving NFO or artwork next to media therefore work as
  for X.

**Archive-owned** (read-only, never changed through the view, R2) is exactly:
1. **A set's pieces.** Every real file the plugin recognises as a piece of a usable archive set
   in that folder: the archive, its volumes and split pieces. These are hidden in the listing,
   since the set appears as one entry, and are refused by name.
2. **The set's entry** (folder or file) shown in their place.
3. **Everything inside such an entry.**
4. **Any rename or delete of a real folder that contains an archive-owned file at any depth.** A
   move of that folder would move the archive. A recursive delete stops at the archive's entry,
   because deleting it is refused.

5. **An archive ignored because a real folder has its name** (A3). It is listed as the plain
   file it is, but is archive-owned (round 5 finding 1).
6. **Recovery and checksum files** (`.par2`, `.rev`, `.sfv`) **only when the same folder holds an
   archive** (a set of 1, or one ignored as in 5). In a folder with no archive they are ordinary
   files, so a plain folder holding one is deleted from the server as before (R7.3, round 5
   correction). Rule 4 counts only archives, so such a folder can also be renamed and removed.

"Changed" includes opening: an open asking for write access, `O_TRUNC` (which truncates even with
`O_RDONLY` on Linux), `O_APPEND` or `O_CREAT` is a change and goes through the same rule, and so
does truncating an open handle. A plain read-only open of an archive-owned file that is listed as
a file (5, 6) still works.

Refused operations fail with `EROFS`. A new file created through the view whose name is a piece
name of an existing set is refused. A name already shown as a set's entry gives `EEXIST` as usual.
Anything else is ordinary, including a new archive file written through the view: once written,
it is an archive, and from then on it is archive-owned. Sets the plugin recognises but skips
(missing piece, encrypted, corrupt) are hidden whole, as in ADR 0003. Their pieces are
archive-owned too. Files of a format that is switched off or unavailable (T8) are not recognised:
they show as the plain files they are.

The rule is implemented once, in the portable `ArchiveView`, and unit-tested without a mount.

## 4. Changes in X reach V and the library
- **The view reads X live.** A folder's archive layout is cached by the folder's modification
  time, so files added, removed or renamed in X show in V at once. The kernel caches attributes
  for 1 s.
- **Real-time monitoring.** FUSE raises no inotify events for changes made in X, so the plugin
  watches X (inotify on the real folder) and reports each change to
  `ILibraryMonitor.ReportFileSystemChanged` with the V path, for libraries with real-time
  monitoring on (as in ADR 0003).
- **Nothing locks X.** Any program or user may change it while the server runs. T21 tests this
  with a second user.

## 5. What stands at V when the view is not mounted

The four cases in R7.3: before the plugin starts, after a crash, on disable, and with the plugin's
files deleted by hand. Alternatives were measured without the plugin
(`scripts/experiments/view_down.py`, `docs/bench/2026-12-08-view-down-alternatives.json`):

| At V | Ordinary content | After a scan | When the view is back |
|---|---|---|---|
| **symbolic link to X** | listed and playable at the same paths: the server keeps the V path and does not resolve the link | same ids (same paths) and watch state | same ids |
| empty folder | not available (files missing) | items kept: Jellyfin 12.4 keeps a library root's items when the root is empty, but they do not play | same ids |
| nothing (missing) | not available | items kept, unplayable | same ids |
| bind mount of X | would be ideal, but needs root (R1.3) | - | - |
| a second pass-through FUSE | needs the plugin running, so it fails exactly in the crash and deleted cases | - | - |

**Decision: a link to X at V whenever the view is not mounted.**
- The plugin turns the link into an empty folder just before mounting, and back into the link
  after unmounting.
- After a crash, the single crash guard (§7) unmounts lazily and puts the link back.
- Before the plugin starts, on disable, and with the plugin deleted by hand, the link left by the
  last unmount is there.

While V is a link, archives appear as raw files, which the server ignores. A scan in that state
removes the archive items (they come back with the same ids and watch state, as measured in ADR
0003's view-down row) but keeps every ordinary item. While the plugin runs, it still cancels
library scans when a view that should be up is down (ADR 0003), so nothing is removed until the
view is back.

**What this leaves behind with the plugin deleted by hand:** the library still points at V, and
V is a link to X. Ordinary content keeps working with the same ids, which is what R7.3 asks.
But R5.3 says what the plugin left must disappear on the next start or scan, and with no plugin
code running nothing can repoint the library. This conflict is recorded as SPEC_QUESTIONS 8. The
conservative reading keeps content and watch state rather than removing the link. T6/T20 in Full
mode report the link and the views folder as added paths.

## 6. In place (advanced, off by default)
- The setting "Show archives in place (advanced)" mounts the view on X itself, as in ADR 0003,
  with no repointing. It warns first that X is then locked for every other program and user
  while the server runs.
- It applies only to libraries in Full mode.
- Where fusermount3 refuses (no write access), the library stays as it is, with an error on the
  settings page. There is no separate-path fallback and no manual step any more.

## 7. Helper processes
- ADR 0003 had one `/bin/sh` watchdog per view, plus one `fusermount3` per view while
  `auto_unmount` was on.
- `auto_unmount` does not work for these mounts on fuse3 3.14 anyway, so it is dropped.
- One crash guard serves all views: a single `/bin/sh` child holding the list of mount points and
  links, started again whenever that list changes. Its command line carries only paths and FUSE
  connection numbers. It waits for the server process to end, ends each view's connection, unmounts
  the view lazily and puts the link back.
- **Ending the connection is needed (0.1.2.0).** The views are served by the server's own process.
  If that is killed while one of its threads waits for an answer from a view, the kernel does not let
  the thread go before the answer comes, and nobody is left to give it: the process stays as a zombie
  and keeps its port, and the server cannot start again. Measured with `leaving.py crash`, killing the
  server while it reads through its views: stuck in 3 of 3 tries before, in none of 5 after. The guard
  therefore looks at the process's state, not only at whether it exists. Ending a connection takes
  fusectl (`/sys/fs/fuse/connections/<n>/abort`, allowed to the view's owner; mounted on systemd
  hosts) or root (`umount -f`).
- **What this cannot cover:** the guard killed together with the server, and a container where the
  server is not root (no fusectl there). The views therefore go first in a shutdown, before the server
  waits for its clients, so that a stop that takes too long does not end like this. A clean solution
  would keep the FUSE device out of the server's file table (a thread of its own with
  `unshare(CLONE_FILES)`), which needs libfuse 3.14 and a request loop of our own: not in 0.1.2.0.
- Helpers for N views: 1. The FUSE request loops are threads in the server process.
- If the guard dies, nothing changes while the server runs. The plugin's 30 s check sees it gone,
  logs it, and starts it again. If the server crashes before that, the next start removes stale
  views (only `fuse.archivefolders` mounts) and restores the links.

## 8. Space
- A view is computed on demand. On disk the view root holds, per view, one folder named by the
  hash and either an empty mount-point folder (mounted) or a link (not mounted).
- `du` of the root without crossing mounts is a few KiB of directory entries. T21 checks that
  every file under the root, seen without the mounts, is an empty folder or a link.

## Consequences
- A library in Full mode reaches its content through V, and the library's location shows V.
- Turning Full mode on or off costs one scan of that library, plus a short period where it shows
  both sets.
- Watch state, favourites, positions, playlists and collections are carried. Metadata, images and
  trickplay are made again once.
- A server can mix Basic and Full libraries. Inside a view archives are folders, so the Basic-mode
  code finds nothing to do there.
- Deleting the plugin by hand in Full mode leaves the link and the library pointing at it
  (SPEC_QUESTIONS 8).

## Implementation notes (2026-12-08, Stage 2)
Found while building and smoke-testing (`scripts/experiments/full_switch_smoke.py`,
`full_lifecycle_smoke.py`; results in `docs/bench/2026-12-08-switch-smoke.json` and
`-lifecycle-smoke.json`):
- **Refusal codes.** Renaming, moving or removing an archive's entry, and moving a folder that holds
  archives, return `EROFS`. Writing or deleting *inside* an archive's entry returns `EACCES`: the
  entries are shown with modes 0444/0555, and the kernel's `default_permissions` check refuses
  before the plugin is asked. Either way nothing changes. T21 accepts any refusal and checks the
  archives' bytes.
- **V when no library uses it.** When Full mode is turned off, on disable and on uninstall the
  library points at X again, so nothing needs V. V (link or empty folder) and its hash folder are
  then removed; the stored name stays, so turning Full mode on again gives the same V. The link
  stays only while a library still points at V and the view is down: server stopped, crash, FUSE
  unusable, or plugin deleted by hand.
- **Validation after a repoint.** `ValidateTopLibraryFolders` followed by `ValidateChildren` on
  each of the library's physical folders, as the Dashboard does after a library change.
  Validating the collection folder alone does not reach the new location.
- **The view's root** is reached through `/proc/self/fd/N`, a link. Calls that do not follow links
  (lstat, lchown, utimensat with `AT_SYMLINK_NOFOLLOW`) are given `…/N/.`, so they act on the
  folder itself.
- **Listener.** It is started before a library switches back to Basic mode (the switch makes Basic
  items and probes them through it), and when a library is added while every other library is in
  Full mode.
- **In place** carries user data by saving and restoring it, because old and new items never exist
  at the same time. Playlist entries of items inside archives are not carried in place. Ordinary
  items keep their ids there, so their entries stay.
