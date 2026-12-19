# Baseline

Application commit: `088b9ae`, no uncommitted changes in `WebApi/`. Date: 2026-12-18. Every cell reads run 1 / run 2.

**Correction:** the `complete` latencies below are for parts uploaded minutes earlier and read back from disk. Completing right after upload has a p50 near 0.9 s at 0.22/s; see [RESULTS.md](RESULTS.md).

## Environment and load

| | |
|---|---|
| Machine | VMware VM, Windows Server 2025, 8 vCPU Xeon E5-2650 v2 (no SHA-NI), 16 GB RAM, virtual SAS disk |
| Runtime | .NET 10.0.15 (SDK 10.0.404), Release |
| Limits on the API | 1 core (affinity), `DOTNET_PROCESSOR_COUNT=1`, workstation GC, 192 MiB GC heap limit |
| Settings | SQLite; `MaxConcurrentDiskIo=4`, `MergeParallelism=2`; quotas off; dedup and background compression on (defaults) |
| Load | Open loop, constant rate, on other cores. Latency counts from the intended send time |
| Window | 75 s warm-up discarded, then 30 s (150 s for `complete`). Fresh process per level |

This is not a container. Docker is not installed here, so the limits only imitate `docker-compose.yml`, and nothing below shows how the 256 MiB cgroup limit behaves on Linux.

## Measurement floor: GET /health/live

| scenario | rate/s | n | p50 ms | p95 ms | p99 ms | p99.9 ms | max ms | CPU % | WS max MiB | GC heap MiB | GC committed MiB | alloc MiB/s | Gen2/min | GC % | TP queue max | commit |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| noop | 140 | 4200 / 4200 | 0.81 / 0.72 | 1.71 / 1.7 | 9.8 / 9.76 | 27.71 / 48.66 | 35.11 / 104.28 | 10.3 / 10 | 116.9 / 118.7 | 8 / 4 | 17.7 / 19.7 | 0.9 / 0.9 | 0 / 0 | 0.01 / 0.01 | 1 / 1 | 088b9ae |
| noop | 500 | 15000 / 15000 | 0.53 / 0.49 | 1.66 / 1.33 | 16.52 / 8.55 | 56.86 / 29.14 | 72.63 / 36.28 | 21.9 / 23.4 | 119.3 / 119.7 | 10.1 / 6.1 | 20.1 / 20.2 | 3 / 3 | 0 / 0 | 0.04 / 0.03 | 5 / 1 | 088b9ae |

The floor's own p99 is 9-17 ms, so a status p99 change of a few milliseconds cannot be demonstrated on this VM.

## HEAD /status

| scenario | rate/s | n | p50 ms | p95 ms | p99 ms | p99.9 ms | max ms | CPU % | WS max MiB | GC heap MiB | GC committed MiB | alloc MiB/s | Gen2/min | GC % | TP queue max | commit |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| status-head | 140 | 4200 / 4200 | 1.62 / 1.88 | 3.17 / 3.41 | 4.56 / 6.1 | 10.91 / 22.92 | 24.6 / 33.64 | 21.3 / 22.3 | 125 / 129.1 | 10.4 / 11.2 | 23.8 / 28.3 | 12.9 / 13.2 | 0 / 2 | 0.28 / 0.36 | 1 / 1 | 088b9ae |
| status-head | 280 | 8400 / 8400 | 1.39 / 1.44 | 2.94 / 3.17 | 5.28 / 11.24 | 54.57 / 57.43 | 81.69 / 76.23 | 36 / 39.5 | 131 / 130.7 | 13.7 / 11.1 | 29.5 / 29.5 | 26.4 / 26.4 | 2 / 2 | 0.7 / 0.67 | 2 / 0 | 088b9ae |
| status-head | 420 | 12600 / 12600 | 1.31 / 1.36 | 3.24 / 3.9 | 8.14 / 33.12 | 18.66 / 105.53 | 35.84 / 153.75 | 51.3 / 53.2 | 132.6 / 135.4 | 19.1 / 17.7 | 30.6 / 33.2 | 39.6 / 39.6 | 0 / 0 | 0.89 / 0.99 | 1 / 1 | 088b9ae |
| status-head | 500 | 15000 / 15000 | 1.14 / 1.28 | 3.33 / 3.7 | 23.39 / 13.23 | 125.84 / 38.29 | 155.26 / 53.73 | 56.5 / 57.9 | 187.8 / 142.3 | 64 / 20.6 | 80.5 / 39.8 | 47.1 / 47 | 0 / 0 | 0.99 / 0.98 | 1 / 1 | 088b9ae |

## PUT chunk, 32 MiB

| scenario | rate/s | n | p50 ms | p95 ms | p99 ms | p99.9 ms | max ms | CPU % | WS max MiB | GC heap MiB | GC committed MiB | alloc MiB/s | Gen2/min | GC % | TP queue max | commit |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| chunk | 1.5 | 45 / 45 | 139.43 / 205.11 | 230.46 / 401.33 | 280.67 / 642.89 | 280.67 / 642.89 | 280.67 / 642.89 | 25.1 / 36.5 | 132.8 / 132.7 | 12.2 / 12.3 | 21.9 / 21.9 | 0.1 / 0.1 | 0 / 0 | 0 / 0 | 0 / 2 | 088b9ae |
| chunk | 3 | 90 / 90 | 142.81 / 170.04 | 218.95 / 224.72 | 268.43 / 275.01 | 268.43 / 275.01 | 268.43 / 275.01 | 45 / 46.3 | 137.8 / 134.7 | 13.4 / 8.5 | 26.9 / 26.2 | 0.3 / 0.2 | 0 / 0 | 0.01 / 0.03 | 0 / 1 | 088b9ae |
| chunk | 4.5 | 135 / 135 | 128.22 / 149.86 | 227.79 / 223.1 | 237.48 / 261.15 | 314.54 / 279.36 | 314.54 / 279.36 | 60 / 68.1 | 135.8 / 138.9 | 15.4 / 14.5 | 25.1 / 28.1 | 0.3 / 0.3 | 0 / 0 | 0.02 / 0 | 1 / 2 | 088b9ae |
| chunk | 5.4 | 162 / 162 | 150.56 / 144.16 | 320.54 / 224.21 | 463.41 / 297.02 | 508.08 / 325.01 | 508.08 / 325.01 | 77.4 / 77.6 | 146 / 142.7 | 20 / 16.9 | 34.9 / 32.1 | 0.4 / 0.4 | 0 / 0 | 0.03 / 0.01 | 2 / 2 | 088b9ae |

Measured with the older generator, which could send up to one timer tick (about 15 ms) late. n is 45-162, so p99 is the slowest one or two requests.

## POST complete until Completed, 2 x 32 MiB, unique random content

| scenario | rate/s | n | p50 ms | p95 ms | p99 ms | p99.9 ms | max ms | CPU % | WS max MiB | GC heap MiB | GC committed MiB | alloc MiB/s | Gen2/min | GC % | TP queue max | commit |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| complete | 0.06 | 9 / 9 | 870.07 / 890.17 | 1187.91 / 1027.37 | 1187.91 / 1027.37 | 1187.91 / 1027.37 | 1187.91 / 1027.37 | 13 / 11.5 | 213.5 / 156 | 29 / 27.9 | 43.2 / 42.8 | 0.1 / 0.1 | 0 / 0 | 0.01 / 0.01 | 0 / 2 | 088b9ae |
| complete | 0.12 | 18 / 18 | 1925.27 / 2221.92 | 3622.86 / 21930.5 | 3622.86 / 21930.5 | 3622.86 / 21930.5 | 3622.86 / 21930.5 | 21.4 / 20.1 | 216.9 / 195.8 | 41 / 36.8 | 46.1 / 46.6 | 0.2 / 0.2 | 0.4 / 0 | 0.01 / 0 | 2 / 5 | 088b9ae |
| complete | 0.18 | 27 / 27 | 2744.73 / 2395.65 | 3541.74 / 3486.02 | 3550.08 / 3726.8 | 3550.08 / 3726.8 | 3550.08 / 3726.8 | 32.7 / 32.4 | 209.4 / 220.6 | 36.6 / 38.4 | 46.6 / 47.8 | 0.3 / 0.2 | 0 / 0.4 | 0.01 / 0.01 | 3 / 3 | 088b9ae |
| complete | 0.22 | 33 / 33 | 2343.83 / 2638 | 3886.88 / 3778.59 | 4155.99 / 4352.2 | 4155.99 / 4352.2 | 4155.99 / 4352.2 | 39.5 / 39.6 | 194.4 / 225.4 | 34.2 / 47.5 | 49.2 / 60.9 | 0.3 / 0.3 | 0.8 / 0 | 0.02 / 0.01 | 3 / 2 | 088b9ae |

n is 9-33: p95 and above are effectively the maximum. Polling adds up to 50 ms. Run 2 at 0.12/s contains one 21.9 s completion that is not explained.

## Warm-up (HEAD at 165/s, one 3-minute run)

| Time under load | User CPU (cores) | Methods compiled/s |
|---|---|---|
| 0-60 s | 0.40-0.51 | 50-227 |
| after 60 s | 0.15-0.24 | 0-6 |

## Results that must not be used

| File in `perf/results` | Why |
|---|---|
| `baseline.jsonl`, `probe.jsonl` | 5 s warm-up: measured JIT compilation; memory maxima may be doubled |
| `baseline-warm.jsonl` | Spans several commits, some with uncommitted edits |
| `complete` rows of `baseline-088b9ae.jsonl`, `ab-no-compression.jsonl`, `ab-no-dedup.jsonl` | Every file had the same bytes, so dedup skipped the real work |

Fixed in the tools since: a sleep that could send requests late, identical file content, and counter samples sharing a timestamp being summed (a 157 MiB working set was reported as 313 MiB).

## Reproduce

```powershell
./perf/benchmarks/baseline-all.ps1 -Label my-run          # needs dotnet-counters and python
dotnet run -c Release --project perf/benchmarks/Micro -- --filter *
```
