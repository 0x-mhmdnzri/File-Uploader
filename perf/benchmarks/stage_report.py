"""Per-stage timing of `complete` from a stage log (lines: milliseconds,upload id,mark).
The log comes from a temporarily instrumented build; the app itself does not write it.
Usage: python stage_report.py <stage.csv> <skip first N uploads (warm-up)>"""
import sys
from collections import defaultdict

up = defaultdict(dict)
for line in open(sys.argv[1], encoding="utf-8"):
    t, i, m = line.strip().split(",")
    up[i.replace("-", "").lower()].setdefault(m, float(t))
rows = [m for m in sorted((m for m in up.values() if "c0" in m), key=lambda m: m["c0"])][int(sys.argv[2]):]
for m in rows:
    if "p0" not in m and "p0-nosig" in m:
        m["p0"] = m["p0-nosig"]
rows = [m for m in rows if "p6" in m and "p0" in m]

stages = [("request: checks, DB", "c0", "c1"), ("hash parts", "c1", "c2"),
          ("  of which read", None, "v-read"), ("  of which hash", None, "v-hash"), ("after hash, DB", "c2", "c3"),
          ("queue wait", "c3", "p0"), ("verify parts", "p0", "p1"), ("before merge", "p1", "p2"),
          ("merge: copy", "p2", "m1"), ("merge: flush", "m1", "m2"), ("merge: close", "m2", "p3"),
          ("type check", "p3", "p4"), ("fingerprint", "p4", "p5"), ("finish, DB", "p5", "p6"),
          ("TOTAL", "c0", "p6")]


def stats(v):
    v = sorted(v)
    return f"{v[(len(v) - 1) // 2]:.0f} | {v[-1]:.0f}" if v else "- | -"


# Background compression intervals (z1..z4): does a completion that overlaps one take longer?
z = [(m["z1"], m["z4"]) for m in up.values() if "z1" in m and "z4" in m]


def overlap(m):
    return sum(max(0.0, min(m["p6"], b) - max(m["c0"], a)) for a, b in z)


hit = [m for m in rows if overlap(m) > 50]
free = [m for m in rows if overlap(m) <= 50]
slow = max(rows, key=lambda m: m["p6"] - m["c0"])
print(f"uploads={len(rows)} overlapping compression={len(hit)} re-hashed by recovery={sum('p0-nosig' in m for m in rows)}")
print("| stage | all p50 | all max | overlap p50 | overlap max | free p50 | free max | slowest upload |")
print("|---|---|---|---|---|---|---|---|")
for name, a, b in stages:
    d = lambda ms: [m[b] - (m[a] if a else 0) for m in ms if (a is None or a in m) and b in m]
    print(f"| {name} | {stats(d(rows))} | {stats(d(hit))} | {stats(d(free))} | {(d([slow]) or [float('nan')])[0]:.0f} |")
for name, a, b in [("compress", "z1", "z2"), ("compress: flush", "z2", "z3"), ("compress: verify", "z3", "z4")]:
    v = [m[b] - m[a] for m in up.values() if a in m and b in m]
    print(f"{name}: p50 | max = {stats(v)} (n={len(v)})")
