"""Slice a dotnet-counters CSV to a load level's measured window and summarize it.
Usage: python summarize_counters.py <counters.csv> <windowStart> <windowEnd>   (local time, ISO)
Prints one JSON object.
"""
import csv, json, sys
from datetime import datetime

path, start, end = sys.argv[1], datetime.fromisoformat(sys.argv[2]), datetime.fromisoformat(sys.argv[3])
# dotnet-counters stamps rows to the second, so two 1 s samples can share a timestamp. Summing them
# doubled gauges (a 157 MiB working set read as 313 MiB): average duplicates instead, and count
# GC collections from the raw rows.
raw = {}
counts = {}
with open(path, newline="", encoding="utf-8") as f:
    for r in csv.DictReader(f):
        try:
            ts = datetime.strptime(r["Timestamp"], "%m/%d/%Y %H:%M:%S")
        except ValueError:
            continue
        if start <= ts <= end:
            v = float(r["Mean/Increment"] or 0)
            raw.setdefault(r["Counter Name"], {}).setdefault(ts, []).append(v)
            counts[r["Counter Name"]] = counts.get(r["Counter Name"], 0.0) + v
rows = {n: {ts: sum(v) / len(v) for ts, v in pts.items()} for n, pts in raw.items()}


def series(prefix):
    out = {}
    for name, pts in rows.items():
        if name.startswith(prefix):
            for ts, v in pts.items():
                out[ts] = out.get(ts, 0.0) + v
    return list(out.values())


def mean(v): return sum(v) / len(v) if v else float("nan")


seconds = max(1, (end - start).total_seconds())
cpu = series("dotnet.process.cpu.time")
gc_pause = series("dotnet.gc.pause.time")
print(json.dumps({
    "cpuPct": round(mean(cpu) * 100, 1),                           # 100 = one full core
    "workingSetMiBMax": round(max(series("dotnet.process.memory.working_set"), default=0) / 2**20, 1),
    "gcHeapMiBMax": round(max(series("dotnet.gc.last_collection.heap.size"), default=0) / 2**20, 1),
    "gcCommittedMiBMax": round(max(series("dotnet.gc.last_collection.memory.committed_size"), default=0) / 2**20, 1),
    "fragmentationMiBMax": round(max(series("dotnet.gc.last_collection.heap.fragmentation.size"), default=0) / 2**20, 1),
    "allocMiBps": round(mean(series("dotnet.gc.heap.total_allocated")) / 2**20, 1),
    "gen2PerMin": round(counts.get("dotnet.gc.collections ({collection} / 1 sec)[gc.heap.generation=gen2]", 0) * 60 / seconds, 1),
    "gen0PerMin": round(counts.get("dotnet.gc.collections ({collection} / 1 sec)[gc.heap.generation=gen0]", 0) * 60 / seconds, 1),
    "gcTimePct": round(mean(gc_pause) * 100, 2),
    "threadPoolQueueMax": round(max(series("dotnet.thread_pool.queue.length"), default=0), 1),
    "threadsMax": round(max(series("dotnet.thread_pool.thread.count"), default=0), 1),
    "lockContentionPerSec": round(mean(series("dotnet.monitor.lock_contentions")), 1),
    "samples": len(cpu),
}))
