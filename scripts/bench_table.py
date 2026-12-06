#!/usr/bin/env python3
"""Render ArchiveFolders.Probe bench JSON lines as a markdown table with the T3 targets applied.
T3: stored entries start and seek within 1 s; compressed entries start within 3 s and seek back to
an already-played position within 2 s. (Forward jumps into unplayed compressed data have no target.)"""
import json, sys
rows = [json.loads(l) for l in open(sys.argv[1]) if l.strip()]
print("| Archive | Stored | First byte (open+list+read) | Jump to 50% | Back to 25% | Jump to 90% | Back to 10% | Peak memory | Bytes equal | T3 target |")
print("|---|---|---|---|---|---|---|---|---|---|")
for r in rows:
    if r["stored"]:
        ok = r["firstByteMs"] <= 1000 and max(r["jumpTo50Ms"], r["backTo25Ms"], r["jumpTo90Ms"], r["backTo10Ms"]) <= 1000
    else:
        ok = r["firstByteMs"] <= 3000 and max(r["backTo25Ms"], r["backTo10Ms"]) <= 2000
    ms = lambda v: f"{v:,.0f} ms" if v >= 10 else f"{v} ms"
    print(f"| {r['archive']} | {'yes' if r['stored'] else 'no'} | {ms(r['firstByteMs'])} | {ms(r['jumpTo50Ms'])} | {ms(r['backTo25Ms'])} | "
          f"{ms(r['jumpTo90Ms'])} | {ms(r['backTo10Ms'])} | {r['peakMemoryMB']} MB | {r['bytesEqual']} | {'met' if ok else '**missed**'} |")
