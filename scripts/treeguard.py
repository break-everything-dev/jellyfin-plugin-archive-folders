#!/usr/bin/env python3
"""Prove that a directory tree was not touched.

  treeguard.py snapshot DIR SNAPSHOT.json
  treeguard.py verify   DIR SNAPSHOT.json [--names-only] [--ignore GLOB ...]

snapshot  records, for every file, directory and symlink under DIR: type, size,
          permissions, owner, modification time, inode-change time and (files)
          SHA-256.
verify    re-scans DIR and exits 1, listing every difference, if anything was
          added, removed or changed. Access time is deliberately not recorded:
          reading a file is allowed, changing it is not.

--names-only  compare only which paths exist (for "no leftovers" checks on
              directories whose contents legitimately change, such as a
              Jellyfin data directory).
--ignore      shell-style pattern, matched against the relative path, to leave
              out of the comparison. May be repeated.
"""
import argparse
import fnmatch
import hashlib
import json
import os
import stat
import sys


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def scan(root, with_hash=True):
    entries = {}
    root = os.path.abspath(root)
    for current, dirs, files in os.walk(root, followlinks=False):
        for name in sorted(dirs + files):
            full = os.path.join(current, name)
            rel = os.path.relpath(full, root)
            info = os.lstat(full)
            if stat.S_ISLNK(info.st_mode):
                kind, extra = "link", os.readlink(full)
            elif stat.S_ISDIR(info.st_mode):
                kind, extra = "dir", None
            elif stat.S_ISREG(info.st_mode):
                kind, extra = "file", (sha256(full) if with_hash else None)
            else:
                kind, extra = "other", None
            entries[rel] = {
                "type": kind,
                "size": info.st_size if kind == "file" else None,
                "mode": stat.S_IMODE(info.st_mode),
                "owner": f"{info.st_uid}:{info.st_gid}",
                "mtime_ns": info.st_mtime_ns,
                "ctime_ns": info.st_ctime_ns,
                "data": extra,
            }
    return entries


def ignored(path, patterns):
    return any(fnmatch.fnmatch(path, pattern) for pattern in patterns)


def main():
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("command", choices=["snapshot", "verify"])
    parser.add_argument("directory")
    parser.add_argument("snapshot")
    parser.add_argument("--names-only", action="store_true")
    parser.add_argument("--ignore", action="append", default=[])
    args = parser.parse_args()

    if not os.path.isdir(args.directory):
        sys.exit(f"treeguard: not a directory: {args.directory}")

    if args.command == "snapshot":
        entries = scan(args.directory)
        with open(args.snapshot, "w", encoding="utf-8") as handle:
            json.dump(entries, handle, indent=1, sort_keys=True)
        print(f"treeguard: recorded {len(entries)} entries from {args.directory}")
        return

    with open(args.snapshot, encoding="utf-8") as handle:
        before = json.load(handle)
    after = scan(args.directory, with_hash=not args.names_only)
    before = {p: e for p, e in before.items() if not ignored(p, args.ignore)}
    after = {p: e for p, e in after.items() if not ignored(p, args.ignore)}

    problems = []
    for path in sorted(set(before) - set(after)):
        problems.append(f"REMOVED  {path}")
    for path in sorted(set(after) - set(before)):
        problems.append(f"ADDED    {path}")
    if not args.names_only:
        for path in sorted(set(before) & set(after)):
            changed = [key for key in before[path] if before[path][key] != after[path].get(key)]
            if changed:
                problems.append(f"CHANGED  {path}  ({', '.join(changed)})")

    if problems:
        print(f"treeguard: FAIL - {len(problems)} difference(s) in {args.directory}")
        for line in problems:
            print("  " + line)
        sys.exit(1)
    print(f"treeguard: OK - {len(after)} entries identical in {args.directory}")


if __name__ == "__main__":
    main()
