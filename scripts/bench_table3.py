"""Benchmark table from repeated Probe runs: median (min-max) per archive and column.
usage: bench_table3.py runs.jsonl   (one JSON line per `ArchiveFolders.Probe bench` run)"""
import json
import statistics
import sys

rows = [json.loads(line) for line in open(sys.argv[1]) if line.strip()]
order = list(dict.fromkeys(r["archive"] for r in rows))
cols = [("firstByteMs", "First byte (open+list+read)"), ("jumpTo50Ms", "Jump to 50%"), ("backTo25Ms", "Back to 25%"),
        ("jumpTo90Ms", "Jump to 90%"), ("backTo10Ms", "Back to 10%")]


def ms(v):
    return f"{v / 1000:,.1f} s" if v >= 1000 else (f"{v:.0f} ms" if v >= 10 else f"{v:.1f} ms")


print("| Archive | Stored | " + " | ".join(c[1] for c in cols) + " | Peak memory | Bytes equal | T3 target (median) |")
print("|---|---|" + "---|" * len(cols) + "---|---|---|")
for name in order:
    runs = [r for r in rows if r["archive"] == name]
    med = {k: statistics.median(r[k] for r in runs) for k, _ in cols}
    cells = []
    for k, _ in cols:
        vals = [r[k] for r in runs]
        cells.append(f"{ms(med[k])} ({ms(min(vals))}-{ms(max(vals))})")
    stored = runs[0]["stored"]
    if stored:
        ok = all(med[k] <= 1000 for k, _ in cols)
    else:
        ok = med["firstByteMs"] <= 3000 and med["backTo25Ms"] <= 2000 and med["backTo10Ms"] <= 2000
    print(f"| {name} | {'yes' if stored else 'no'} | " + " | ".join(cells)
          + f" | {max(r['peakMemoryMB'] for r in runs):g} MB | {all(r['bytesEqual'] for r in runs)} | {'met' if ok else '**missed**'} |")
print(f"\n{len(rows)} runs, {len(rows) // len(order)} per archive.")
