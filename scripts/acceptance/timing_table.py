#!/usr/bin/env python3
"""Render artifacts/acceptance/T3_timings.json (written by the suite's T3) as a markdown table.

T3 targets: stored entries start and seek within 1 s; compressed entries start within 3 s and seek
back to an already-played position within 2 s. Times are seconds measured through the server
(/Videos|Audio/{id}/stream with a Range header), max and median over the variant's media items."""
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import timing_ok  # noqa: E402  (the suite's own T3 rule)

path = sys.argv[1] if len(sys.argv) > 1 else "artifacts/acceptance/T3_timings.json"
data = json.load(open(path))
print("| Variant | Class | Items | Start max / median | Seek forward max | Read at end max | Seek back max | T3 |")
print("|---|---|---|---|---|---|---|---|")
for name in sorted(data):
    r = data[name]
    ok, _ = timing_ok(r)
    print(f"| {name} | {r['class']} | {r['items']} | {r['start']['max']:.3f} / {r['start']['median']:.3f} s | "
          f"{r['seek']['max']:.3f} s | {r['end']['max']:.3f} s | {r['seek_back']['max']:.3f} s | {'met' if ok else '**missed**'} |")
