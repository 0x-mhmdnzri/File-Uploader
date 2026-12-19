"""Recompute the dotnet-counters fields of an existing results JSONL from the counters CSVs that
run-load.ps1 left in its work dir (counters-<scenario>-<rate>-<run>.csv; only the latest run of a
given scenario/rate/run survives, so rows whose CSV was overwritten are left untouched and flagged).
Usage: python resummarize.py <results.jsonl> <workdir>"""
import json, os, subprocess, sys
from datetime import datetime
path, work = sys.argv[1], sys.argv[2]
here = os.path.dirname(os.path.abspath(__file__))
out = []
for line in open(path, encoding="utf-8-sig"):
    r = json.loads(line)
    rate = r["targetRps"]
    rate_s = str(int(rate)) if float(rate).is_integer() else str(rate)
    csvp = os.path.join(work, f"counters-{r['scenario']}-{rate_s}-{r['run']}.csv")
    ok = False
    if os.path.exists(csvp):
        # The CSV must cover this row's window, or it belongs to a later run.
        first = open(csvp, encoding="utf-8").readlines()[1:2]
        if first:
            ts = datetime.strptime(first[0].split(",")[0], "%m/%d/%Y %H:%M:%S")
            ok = ts <= datetime.fromisoformat(r["windowStart"]) <= ts.replace(hour=23, minute=59)
    if ok:
        res = json.loads(subprocess.check_output([sys.executable, os.path.join(here, "summarize_counters.py"),
                                                  csvp, r["windowStart"], r["windowEnd"]]))
        r.update(res); r["countersFixed"] = True
    else:
        r["countersFixed"] = False
    out.append(r)
with open(path, "w", encoding="utf-8") as f:
    for r in out: f.write(json.dumps(r) + "\n")
print(sum(r["countersFixed"] for r in out), "of", len(out), "rows recomputed")
