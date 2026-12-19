"""Markdown table of a results JSONL: one row per (scenario, rate), runs side by side as a / b.
Usage: python table.py <results.jsonl> [scenario]"""
import json, sys
from collections import defaultdict
rows = defaultdict(list)
for line in open(sys.argv[1], encoding="utf-8-sig"):
    r = json.loads(line)
    if len(sys.argv) > 2 and r["scenario"] != sys.argv[2]:
        continue
    if r.get("countersFixed") is False:
        continue  # counters were summarized by the old (duplicate-summing) script and can't be redone
    rows[(r["scenario"], r["targetRps"])].append(r)
cols = [("p50", "p50 ms"), ("p95", "p95 ms"), ("p99", "p99 ms"), ("p999", "p99.9 ms"), ("max", "max ms"),
        ("cpuPct", "CPU %"), ("workingSetMiBMax", "WS max MiB"), ("gcHeapMiBMax", "GC heap MiB"), ("gcCommittedMiBMax", "GC committed MiB"),
        ("allocMiBps", "alloc MiB/s"), ("gen2PerMin", "Gen2/min"), ("gcTimePct", "GC %"), ("threadPoolQueueMax", "TP queue max")]
print("| scenario | rate/s | n | " + " | ".join(c[1] for c in cols) + " | commit |")
print("|" + "---|" * (len(cols) + 4))
for (sc, rate), rs in sorted(rows.items(), key=lambda kv: (kv[0][0], kv[0][1])):
    cells = [" / ".join(f"{r.get(k, float('nan')):g}" for r in rs) for k, _ in cols]
    n = " / ".join(str(r["count"]) for r in rs)
    commits = ", ".join(sorted({r["commit"] for r in rs}))
    print(f"| {sc} | {rate:g} | {n} | " + " | ".join(cells) + f" | {commits} |")
