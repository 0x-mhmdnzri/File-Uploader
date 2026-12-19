# Results (Phases 3 to 5)

Five fixes are applied on top of `088b9ae`, one commit each. ReadyToRun was measured but not applied.
Setup and baseline are in [BASELINE.md](BASELINE.md); the reasoning behind each fix is in [FINDINGS.md](FINDINGS.md).

| # | Fix | Commit | Confirmed effect | Cost |
|---|---|---|---|---|
| 1 | Compression level 6 -> 1 | `6b5a8d4` | CPU 98% -> 48% on compressible uploads, lower median completion time | Stored text about 11% larger |
| 2 | Sequential merge instead of a mapped file | `57f183a` | Peak working set about 65-70 MiB lower | None seen at 64 MiB; larger files not tested |
| 3 | `AddDbContextPool` | `ef49b92` | Allocation down 71% on status requests | `AppDbContext` must hold no per-request state |
| 4 | Compression yields to completions | `9022314` | Slowest completions more than halved | Files are compressed slightly later |
| 5 | Recovery loop reuses the queued job | `500abb9` | No second hash of the parts (shown by a test, not by load) | None known |

**Only fix 4 improves tail latency.** It is shown for p95 and max; 33 samples per run are too few for a separate p99. For fixes 1 to 3 no tail improvement is proven.

## How to read the numbers

- Windows Server 2025 VM, API pinned to 1 core, 192 MiB GC heap limit, workstation GC, SQLite. **Not measured in Docker or on Linux.**
- Open-loop load, latency counted from the intended send time, 75 s warm-up discarded unless stated.
- Before and after ran alternately, two runs each. Cells show run 1 / run 2.
- `complete` has 18 samples per run, so its p99 is the maximum. It is listed as max only.

## Fix 1: compression level

Unique 64 MiB text files, 0.12/s. Both variants use the same build; only `Compression.Level` differs.

| | Level 6 | Level 1 |
|---|---|---|
| CPU % | 98.4 / 98.4 | 47.6 / 48.0 |
| Complete p50, ms | 1624 / 1368 | 906 / 879 |
| Complete max, ms | 3481 / 4021 | 3266 / 3107 |
| Peak working set, MiB | 188 / 212 | 183 / 218 |

- The size cost comes from the in-memory codec benchmark: 16 MiB of synthetic text gives 5.84 MB at level 6 and 6.47 MB at level 1. Real files will differ.
- The `.cmpz` format is unchanged, and existing files are still served.
- To undo it, set `StorageOptions:Compression:Level` to 6.

## Fix 2: sequential merge

Unique 64 MiB random files, 0.12/s.

| | Before | After |
|---|---|---|
| Peak working set, MiB | 217 / 225 | 150 / 155 |
| Complete p50, ms | 1001 / 831 | 818 / 821 |
| Complete max, ms | 1553 / 1134 | 1792 / 1040 |
| CPU % | 21.1 / 15.2 | 19.9 / 19.8 |

- Latency and CPU differences are noise. Only the working-set change is claimed.
- The per-part length check and the flush to disk before parts are deleted are kept. Four new tests cover the merged bytes and wrong-sized parts on both merge paths.
- `SinglePassMergeAndHash=false` still selects the parallel mapped merge. Try it if merging large files on fast storage becomes slower.

## Fix 3: pooled DbContext

`HEAD /status` at 280/s, 8400 requests per run.

| | Before | After |
|---|---|---|
| Allocation, MiB/s | 26.4 / 26.3 | 7.8 / 7.6 |
| CPU % | 40.2 / 38.9 | 30.3 / 37.0 |
| p50, ms | 1.46 / 1.48 | 1.16 / 1.46 |
| p95, ms | 2.98 / 3.10 | 2.58 / 5.92 |
| p99, ms | 6.0 / 11.5 | 13.6 / 10.6 |
| max, ms | 41.7 / 76.8 | 69.4 / 29.5 |

- CPU was lower in both runs, but the size of the gain is uncertain (2 to 10 points).
- The no-op endpoint already shows a p99 of 9-17 ms, so latency changes of this size cannot be resolved here.

## Fix 4: compression yields to completions

64 MiB files, completed 3 s after upload. "Own thread" is the same build with `MaxPauseSeconds=0`.

| Random files, 0.22/s, n=33 | Before | Own thread only | Own thread and pause |
|---|---|---|---|
| p50, ms | 852 / 947 | 905 / 961 | 883 / 929 |
| p95, ms | 2367 / 2594 | 1522 / 1729 | 1130 / 1280 |
| max, ms | 2597 / 2858 | 1565 / 1754 | 1197 / 1289 |
| CPU % | 42.5 / 43.0 | 43.4 / 38.5 | 43.2 / 39.1 |
| Files not yet compressed at the end | 2 / 2 | 2 / 2 | 2 / 2 |

| Text files, 0.12/s, n=18 | Before | Own thread and pause |
|---|---|---|
| p50, ms | 1357 / 1182 | 913 / 885 |
| max, ms | 3092 / 3861 | 1313 / 1700 |
| CPU % | 52.9 / 51.3 | 54.9 / 52.0 |
| Files not yet compressed at the end | 2 / 1 | 2 / 2 |

- Both parts matter: the dedicated thread gives about two thirds of the gain at p95, the pause the rest.
- The wait is capped at `Compression.MaxPauseSeconds` (30 s) per file, so steady completions delay compression but cannot stop it. The load tests never came near that cap.
- Only completions on the same instance are seen. Chunk uploads do not pause compression.
- Three new tests cover the pause with a single disk slot, the cap, and cancellation.

## Fix 5: recovery loop reuses the queued job

In 2 of 234 measured uploads the 5 s recovery loop took an upload whose job was still queued and hashed its parts again, 1.2-1.4 s extra each time. It now uses the queued job and its signatures.

- This is too rare to confirm with the load tests, so no before/after latency is claimed. A test checks that the queued signatures are used, and another that an upload whose job was lost in a crash is still hashed and completed.
- Queued uploads are not skipped. The queue has one reader, and the loop lets a small upload finish while a long merge runs.

## Runtime tuning: ReadyToRun (not applied)

Built outside the repository from `ef49b92` for `win-x64`.

| | Today | ReadyToRun |
|---|---|---|
| Startup to first healthy response, median (range), 5 runs | 4457 ms (4351-4998) | 2828 ms (2300-2934) |
| First 60 s at 280/s: CPU % | 55.5 / 51.6 | 55.5 / 51.2 |
| First 60 s at 280/s: p99, ms | 37 / 123 | 168 / 26 |
| Warmed up: CPU % | 27.6 / 29.7 | 29.0 / 41.0 |
| Warmed up: p99, ms | 7.6 / 94.7 | 7.0 / 19.8 |

- Startup is about 1.6 s faster (37%).
- The idea that it would cut CPU in the first minute (finding 5) is **not supported**: CPU was the same.
- Warmed-up CPU was higher in both runs, though the second run was noisy for both variants. A steady-state cost is not ruled out.
- It makes the publish specific to one platform, so the Dockerfile must name the target architecture.
- **Recommendation:** adopt it only if restart time matters.

## Tests

| Suite | Before the fixes | After fixes 2 and 3 | After fix 4 | After fix 5 |
|---|---|---|---|---|
| WebApi | 41 / 41 | 45 / 45 | 48 / 48 | 51 / 51 (10 new in total) |
| Compressor | 814 / 814 | 814 / 814 | 814 / 814 | 814 / 814 |

Both suites also passed after fix 1. The WebApi suite passed separately on fix 2 alone; the Compressor suite ran once for fixes 2 and 3, which do not touch that library.

## Still open

- **Second SHA-256 (finding 4):** kept. It costs about 0.46 s of CPU per unique 64 MiB file, but it is the only check of the stored content against the original hash after the merge. Comparing with the merged file byte by byte would be cheaper and would miss merge errors.
- **Not measured:** Docker and Linux, mixed workloads, real user files, all fixes combined on every scenario.

## Why some completions were slow (finding 7)

Measured with a temporary build that logs each stage; that logging is not in the application.
Unique 64 MiB random files at 0.22/s, 33 samples per run, alternated.

| | Uploaded minutes before complete (used by all earlier runs) | Uploaded 3 s before complete |
|---|---|---|
| Complete p50, ms | 2353 / 2641 | 926 / 922 |
| Complete max, ms | 4112 / 5263 | 4004 / 3208 |
| Reading the parts, p50 ms | 1166 / 1436 | 61 / 57 |
| Hashing the parts, p50 ms | 805 / 719 | 619 / 585 |

1. **The slow median came from the load generator.** It uploaded every file during setup, so the parts were read back from disk instead of memory. A client that completes right after uploading sees about 0.9 s, mostly hashing. The `complete` medians in BASELINE.md are therefore too high for that case. They still apply when parts have left the file cache. The before/after comparisons above used the same method on both sides.
2. **The slow tail is real and goes with background compression.** With fresh uploads:

| | Not overlapping compression (24 per run) | Overlapping (9 per run) |
|---|---|---|
| p50, ms | 860 / 826 | 1535 / 1420 |
| max, ms | 1202 / 1140 | 3927 / 3149 |

Longer completions are also more likely to overlap something, so this alone is an association. Fix 4 confirmed the cause: giving compression its own thread and a pause removed most of the tail. With fresh uploads, the merge, flush, queue and database stages each have a median under 100 ms.

## Reproduce

```powershell
# Fix 1 (run with Level 6 and 1)
./perf/benchmarks/run-load.ps1 -Scenario complete -Rates 0.12 -Duration 150 -Warmup 75 -LoadGenArgs "--payload text" -ExtraEnv @{ StorageOptions__Compression__Level = "6" } -Label fix1-level6
# Fixes 2 and 3: publish each commit to its own folder, then alternate them
./perf/benchmarks/run-load.ps1 -Scenario complete    -Rates 0.12 -Duration 150 -Warmup 75 -AppDir <publish> -CommitLabel <commit> -Label fix2-A
./perf/benchmarks/run-load.ps1 -Scenario status-head -Rates 280  -Duration 30  -Warmup 75 -AppDir <publish> -CommitLabel <commit> -Label fix3-B
python perf/benchmarks/table.py perf/results/fix2-A.jsonl
# Complete right after upload
./perf/benchmarks/run-load.ps1 -Scenario complete -Rates 0.22 -Duration 150 -Warmup 75 -LoadGenArgs "--upload-lead 3" -Label stage-lead3
python perf/benchmarks/stage_report.py perf/results/stage/lead3-1.csv 17
```

Raw data in `perf/results/`: `fix1-level6`, `fix1-level1`, `fix2-A` (before), `fix2-B` (after), `fix3-B` (before), `fix3-C` (after), `r2r-*`, `stage*`, `pause-*`.
