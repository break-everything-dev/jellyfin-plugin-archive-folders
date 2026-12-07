#!/usr/bin/env python3
"""T15: compare the archive library with reference tools on archives made by other people's tools.

usage: run.py <archives-dir> <probe-dll> <report.md>

For every archive set in <archives-dir> (split sets grouped the way the library groups them), the
library's listing (names, sizes) and the SHA-256 of every entry it reads are compared with what the
reference tool extracts: unrar for RAR, bsdtar for tar and compressed tar, 7z for zip, 7z and single
.gz/.bz2/.xz (zstd for single .zst, which 7z does not read). Reference extraction goes to a scratch
directory under /var/tmp that is deleted after each archive; the archives are opened read-only.
"""
import hashlib, json, os, re, shutil, subprocess, sys

src, probe, report = sys.argv[1], sys.argv[2], sys.argv[3]
scratch = "/var/tmp/t15-ref"
TIMEOUT = 300


def sha(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest().upper()


def reference(rec):
    """Extract with the reference tool; returns ({name: (size, sha)}, tool, error)."""
    pieces = [os.path.join(src, p) for p in rec["pieces"]]
    fmt = rec.get("format")
    shutil.rmtree(scratch, ignore_errors=True)
    os.makedirs(scratch)
    first = pieces[0]
    if fmt == "rar" and len(pieces) > 1 and re.search(r"\.\d{3}$", first):
        # A RAR cut into byte pieces (not RAR volumes): unrar can only read it joined. The joined copy
        # is reference input only, in the scratch area, deleted with it.
        first = os.path.join(scratch, "__joined__.rar")
        with open(first, "wb") as out:
            for piece in pieces:
                with open(piece, "rb") as f:
                    shutil.copyfileobj(f, out)
        os.makedirs(os.path.join(scratch, "x"))
        tool, cmd = "unrar (joined pieces)", ["unrar", "x", "-o+", "-p-", "-y", "-idq", first, os.path.join(scratch, "x") + "/"]
    elif fmt == "rar":
        tool, cmd = "unrar", ["unrar", "x", "-o+", "-p-", "-y", "-idq", first, scratch + "/"]
    elif fmt == "zip" or fmt == "7z":
        target = pieces[-1] if pieces[-1].lower().endswith(".zip") else first
        tool, cmd = "7z", ["7z", "x", "-y", "-p", "-bd", "-o" + scratch, target]
    elif fmt and (fmt == "tar" or fmt.startswith("tar")):
        tool, cmd = "bsdtar", ["bsdtar", "-xf", "-" if len(pieces) > 1 else first, "-C", scratch]
    elif fmt == "zst":
        tool, cmd = "zstd", ["zstd", "-d", "-q", "-c"] + ([first] if len(pieces) == 1 else ["-"])
    elif fmt in ("gz", "bz2", "xz"):
        tool, cmd = "7z", ["7z", "e", "-y", "-bd", "-so", first] if len(pieces) == 1 else ["7z", "e", "-y", "-bd", "-si", "-so", "-t" + {"gz": "gzip", "bz2": "bzip2", "xz": "xz"}[fmt]]
    else:
        return None, "-", f"no reference tool for format {fmt}"
    stdin = None
    if len(pieces) > 1 and ("-" in cmd or "-si" in cmd):
        stdin = subprocess.Popen(["cat"] + pieces, stdout=subprocess.PIPE).stdout
    single = fmt in ("gz", "bz2", "xz", "zst")
    out = open(os.path.join(scratch, "__single__"), "wb") if single else subprocess.DEVNULL
    try:
        r = subprocess.run(cmd, stdin=stdin, stdout=out, stderr=subprocess.PIPE, timeout=TIMEOUT)
    except subprocess.TimeoutExpired:
        return None, tool, "timeout"
    finally:
        if single:
            out.close()
    files = {}
    for root, _, names in os.walk(scratch):
        for n in names:
            p = os.path.join(root, n)
            if os.path.islink(p) or not os.path.isfile(p):
                continue
            if n == "__joined__.rar":
                continue
            rel = os.path.relpath(p, os.path.join(scratch, "x") if os.path.isdir(os.path.join(scratch, "x")) else scratch)
            if single:
                rel = rec["entries"][0]["name"] if rec.get("entries") else rel
            files[rel] = (os.path.getsize(p), sha(p))
    err = None if r.returncode == 0 else f"exit {r.returncode}: {r.stderr.decode(errors='replace').strip()[:200]}"
    return files, tool, err


lines = subprocess.run(["dotnet", probe, src], capture_output=True, text=True, timeout=7200)
if lines.returncode != 0:
    sys.exit("probe failed: " + lines.stderr[-2000:])
records = [json.loads(l) for l in lines.stdout.splitlines() if l.strip()]
rows, counts = [], {}
for rec in records:
    name = rec["pieces"][0] + (f" (+{len(rec['pieces']) - 1} pieces)" if len(rec["pieces"]) > 1 else "")
    if rec["status"] == "not-an-archive":
        verdict, detail, tool = "not-supported-format", "not claimed by the library (left alone)", "-"
    elif rec["status"] == "skipped":
        ref, tool, err = reference(rec) if rec.get("format") else (None, "-", None)
        reason = rec["reason"]
        verdict = "skipped-encrypted" if "password" in reason.lower() or "encrypt" in reason.lower() else "skipped"
        detail = f"library: {reason}; reference: {'ok, ' + str(len(ref)) + ' files' if ref is not None and not err else err}"
        if verdict == "skipped" and ref and not err:
            verdict = "FAIL-skipped-but-reference-reads"
    else:
        ref, tool, err = reference(rec)
        ours = {e["name"]: e for e in rec["entries"]}
        problems = []
        skipped = [e for e in rec["entries"] if "skipped" in e]
        errors = [e for e in rec["entries"] if "error" in e]
        renamed = 0
        if ref is not None:
            # Names that are not valid UTF-8 come back from the reference tool as raw bytes on disk.
            # Match them by those bytes decoded the way the format defines it (tar: Latin-1
            # fallback, zip without the UTF-8 flag: CP437).
            for n in list(ref):
                if n not in ours and n.replace("\\", "/") in ours:
                    ref[n.replace("\\", "/")] = ref.pop(n)  # backslash separators, as the library reads them
                    continue
                if n in ours or not any(0xDC80 <= ord(c) <= 0xDCFF for c in n):
                    continue
                raw = os.fsencode(n)
                for enc in ("latin-1", "cp437"):
                    if raw.decode(enc) in ours:
                        ref[raw.decode(enc)] = ref.pop(n)
                        renamed += 1
                        break
        if ref is None:
            problems.append(f"reference failed: {err}")
        else:
            read = [n for n, e in ours.items() if "skipped" not in e and "error" not in e]
            if err and any(n not in ref for n in read):
                problems.append(f"library read entries the reference could not ({err})")
            missing = sorted(set(ref) - set(ours))
            extra = sorted(set(ours) - set(ref))
            if missing:
                problems.append(f"missing in library: {missing[:5]}")
            if extra and not all("skipped" in ours[x] for x in extra):
                problems.append(f"only in library: {extra[:5]}")
            for n, (size, digest) in ref.items():
                e = ours.get(n)
                if e is None or "skipped" in e or "error" in e:
                    continue
                if e["size"] != size or e["sha256"] != digest:
                    problems.append(f"bytes differ: {n}")
        for e in errors:
            problems.append(f"read error {e['name']}: {e['error'][:120]}")
        if problems:
            verdict = "FAIL"
            detail = "; ".join(problems)[:400]
        elif skipped:
            kinds = sorted({e["skipped"] for e in skipped})
            verdict = "skipped-encrypted" if kinds == ["encrypted"] else "partly-unsupported"
            detail = f"{len(ours) - len(skipped)} entries equal; skipped: {kinds}" + (f"; reference: {err[:120]}" if err else "")
        else:
            verdict, detail = "PASS", f"{len(ours)} entries equal (names, sizes, bytes); peak memory {rec.get('peakMemory', 0) // 1024} KiB" + (f"; {renamed} non-UTF-8 name(s) matched by raw bytes" if renamed else "") + (f"; reference: {err[:120]}" if err else "")
    counts[verdict] = counts.get(verdict, 0) + 1
    rows.append((name, rec.get("format") or "-", tool, verdict, detail))
    print(verdict, "|", name, "|", detail[:160], flush=True)
shutil.rmtree(scratch, ignore_errors=True)

with open(report, "w") as f:
    f.write("# T15 results: archives made by other tools\n\n")
    f.write(f"Source: `{src}` (see docs/TEST_DATA.md for origin, commit and licence).\n")
    f.write("Command: `python3 scripts/t15/run.py <dir> src/ArchiveFolders.Probe/bin/Release/net10.0/ArchiveFolders.Probe.dll docs/T15_RESULTS.md`\n\n")
    f.write("Library level (the archive library both modes use). The plugin's scan of the same archives as a library is checked separately by the acceptance suite's T15.\n\n")
    f.write("| Verdict | Count |\n|---|---|\n")
    for k in sorted(counts):
        f.write(f"| {k} | {counts[k]} |\n")
    f.write("\n| Archive | Format | Reference | Verdict | Detail |\n|---|---|---|---|---|\n")
    for r in sorted(rows, key=lambda r: (not r[3].startswith("FAIL"), r[3], r[0])):
        f.write("| " + " | ".join(str(x).replace("|", "\\|") for x in r) + " |\n")
print(counts)
