# ADR 0005 - Symbolic links in Full mode views

Date: 2026-12-09. Status: accepted (kickoff 5, finding 2).

## Problem
Up to 0.1.0.0 a view skipped every file that was a symbolic link, listed a linked folder but
gave the kernel `lstat` of the link with no `readlink`, so it could not be entered. A library
built on links (a common way to assemble a library from several disks) lost content when it was
switched to Full mode. The view must show what the server sees in the real folder X, and no link
may lead to an archive-owned file for writing (R2).

## What the server does with links in X
Jellyfin reaches X through .NET: enumeration classifies a link by its target (a link to a folder
is a folder, a link to a file is a file, a dangling link is a file); reads follow links; the item
path is the link's path, never the resolved one. A recursive `Directory.Delete` on a linked folder
removes the link only (.NET checks for a link first), and `File.Delete` on a linked file removes
the link.

## Options
1. **Follow links inside the view** (show a link as the file or folder it points to). Reads match
   X, but a deletion does not: a linked folder looks like a real folder, so deleting the item
   recursively deletes the files in the link's target. In X the same action removes only the link.
   Rejected: it loses data that X would keep.
2. **Show links as links, with the target unchanged.** Deletion and listing match X, but the
   kernel resolves an absolute target, or a relative one that climbs out of X, outside the view.
   The server then reaches archives there as raw files that it can write, and archives behind the
   link are not shown as folders. Rejected: it gets round R2.
3. **Show links as links whose targets lead back into the view (chosen).**

## Decision
- Every symbolic link in X is listed in V under its own name, as a link (`S_IFLNK`), with the
  link's own attributes. Deleting, renaming or re-owning it acts on the link, as in X.
- `readlink` on V gives a target that the kernel resolves inside the view:
  - a relative target that never leaves X (checked segment by segment) is returned unchanged;
  - any other target inside X (absolute, or relative through `..`) becomes the same place under V;
  - a target outside X becomes `V/.archivefolders-links/<absolute target>`.
- `.archivefolders-links` is a namespace inside the view. It is never listed, and nothing can be
  created in it. Only paths at or below a target that `readlink` has given out in this mount's
  lifetime resolve there; the folders on the way are passable, empty and read-only. Below a
  target the ordinary view rules apply: archives are folders, archive-owned files are read-only,
  and ordinary files are read and written in place.
- A link whose own name makes it a piece of an archive set (`Film.zip` pointing at a zip
  elsewhere) is read as that piece, so the set is shown as a folder as for a real file. It is
  archive-owned: the link cannot be written, deleted or renamed through the view.
- A write through a link lands on the target's own path in the view, so it is classified where
  the data really is. A link named `notes.txt` that points at an archive is refused (EROFS), as is
  one that points at a `.par2` file.

## Consequences
- The server sees the same names, types and contents in V as in X, and deleting through a link
  behaves as in X. Checked by the mounted tests in
  `src/Jellyfin.Plugin.ArchiveFolders.Tests/LinkTests.cs`. Before the change 6 of 8 failed (see
  `docs/review5/finding2-before.txt`), and 2 passed only because nothing behind a link was
  reachable at all.
- Differences from X:
  - `readlink` gives a view path where X has an absolute path or a relative path that climbs out
    of X.
  - A link that is not named like an archive but points at an archive piece leads to a path the
    view does not list (the piece is shown as its set). The link is dangling in V; in X it is a
    raw archive file that the server would not play.
  - The resolution of `..` in link targets is lexical, as in the target string, not by real
    folders (the kernel resolves it physically). They differ only when a link points through
    another link and then uses `..`.
- A real entry in X named `.archivefolders-links` at the top of the library is not shown in V.
- The link namespace is only as wide as the targets that links in X name. A link to `/` makes the
  whole filesystem reachable through the view, to the server only (R7.3, ADR 0006), as it already
  is through the link in X.

## Checked against R7.3 as restated (kickoff 5 correction, 2026-12-11)
R7.3 now states the outcome: same items, playback and metadata through V as through X for links
to files and folders, relative and absolute, inside or outside X; delete and rename act on the
link; broken links and loops behave as in X; no link makes an archive-owned file writable. The
mechanism above is kept because the mounted `LinkTests` (11) show each of these, including:
- chains of links (a link to a link outside X, for a file, a folder, and an archive file), which
  work because every target `ReadLink` hands out becomes reachable in the namespace;
- a two-link loop (same error in V as in X) and a folder link to `.` (`Self/Self/Self/real.mkv`);
- renaming a file link and a folder link renames the link, and the target stays put;
- a link (or chain) ending at an archive file shows the archive's bytes read-only, as in X, and
  opening it for writing is refused.

**Where the daemon itself follows a link.** The view never enters a link that it lists: it shows
the link and the kernel follows it. Only the parent path of a link *target* in the namespace (for
example `/srv/media` in a target `/srv/media/Film`, when `/srv/media` is itself a link) is opened
by the daemon with the usual path resolution, which follows links in it. That is the same folder
the kernel reaches in X, and the archive-owned rule is applied to the folder actually reached, so
no write gets around it.
