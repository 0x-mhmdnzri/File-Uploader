# Findings (end of Phase 2)

Written before any application code was changed. Findings 1 (option A), 2 and 3 are now fixed, and the ReadyToRun idea in finding 5 was tested; see [RESULTS.md](RESULTS.md). Commit `088b9ae`; setup and caveats are in [BASELINE.md](BASELINE.md).
*Measured* means observed here. *Hypothesis* means inferred and not tested. Ranked by p99, then memory, then CPU.

| # | Finding | Status | Type | Effort | Risk |
|---|---|---|---|---|---|
| 1 | Background compression saturates the core on compressible files | Measured | Reduce | Low | Low to medium |
| 2 | Merge through a mapped file adds about 60 MiB of working set | Measured, cause from code | Reduce | Low | Low |
| 3 | A new DbContext is built for every request | Measured | Reduce | Low | Low |
| 4 | Every unique file is SHA-256 hashed twice | Measured | Reduce | Low | Medium |
| 5 | The first 60 s under load are spent compiling | Measured | Reduce | Low | Low |
| 6 | Dedup hashing runs inside POST complete | Cost measured, impact a hypothesis | Hide | Medium | Medium |
| 7 | Unique random files wait at low CPU | Measured, cause unknown | - | - | - |

## 1. Background compression

`CompressionBackgroundService` -> `FileSystemStorage.CompressExistingFinalFileAsync` -> `CmpzWriter.Compress`

Unique 64 MiB files, compression on vs off, two runs each:

| Content | Rate | Compression | p50 ms | max ms | CPU % |
|---|---|---|---|---|---|
| text | 0.12/s | on | 1930 / 1398 | 4094 / 3059 | 98.3 / 98.3 |
| text | 0.12/s | off | 812 / 806 | 955 / 930 | 10.7 / 10.3 |
| random | 0.18/s | on | 2231 / 2169 | 3459 / 4405 | 31.0 / 32.3 |
| random | 0.18/s | off | 2118 / 1094 | 3470 / 1593 | 18.7 / 16.3 |

For text the effect is clear. For random content CPU falls, but the latency runs disagree, so no latency claim is made.

Codec cost, 16 MiB of the same synthetic text, in memory:

| Codec | Time | Output | Allocated |
|---|---|---|---|
| cmpz level 6 (default) | 2133 ms | 5.84 MB | 23 MB |
| cmpz level 1 | 483 ms | 6.47 MB | 23 MB |
| BCL zlib Optimal | 668 ms | 5.78 MB | 232 B |
| BCL zlib Fastest | 158 ms | 8.57 MB | 232 B |

At level 6 compression runs near 8 MB/s, so a sustained compressible upload rate above that should build a backlog (inferred; backlog length was not recorded).

- **Option A:** default level 6 -> 1. Config only, same format. Output about 11% larger on this data.
- **Option B:** use the BCL deflate encoder inside the `.cmpz` blocks. Same ratio, about 3x faster, no large allocations. It replaces part of the in-house encoder. Whether the stored format can stay unchanged is a hypothesis to check first.

Lowering the thread priority is not proposed: .NET ignores thread priority on Linux.

## 2. Mapped-file merge

When signatures already exist, `MergeAsync` receives `computeHash=false` and takes `MergeParallelThenHashAsync`, which writes through a `MemoryMappedFile`.

512 MiB files: working set 207 MiB with this path, 146 MiB with dedup off (sequential merge). One run each, and the switch also moves the hashing. It does not grow with file size: 64 MiB files also reach 156-225 MiB. From the code, the bound is `MergeParallelism` x chunk size.

- **Fix:** copy sequentially with the pooled buffer, as the hashing merge already does.
- **Cost:** may be slower on storage that benefits from parallel writes. The effect under a Linux cgroup is a hypothesis.

## 3. DbContext per request

| One scope + `GetHeadAsync` | Time | Allocated |
|---|---|---|
| Today (`AddDbContext`) | 677 us | 82.9 KB |
| `AddDbContextPool` | 281 us | 20.4 KB |

Under load a HEAD request allocates about 95 KB, so this is most of it. Expect lower CPU and allocation; a p99 gain would be hidden by the measurement floor.

- **Risk:** pooled contexts are reused, so `AppDbContext` must hold no per-request state. It holds none today.

## 4. Second SHA-256

Dedup hashes the parts (461 ms per 64 MiB with XXH128), then the compression check decompresses and hashes again (496 ms, of which decompression is 36 ms).

- **Fix:** verify the decompressed data against the stored XXH128, falling back to SHA-256 for rows without one.
- **Cost:** XXH128 detects corruption but is not cryptographic. This changes an integrity check, so it needs an explicit decision.

## 5. JIT warm-up

User CPU is roughly double for the first 60 s under load (one run). Candidate: ReadyToRun publishing, at the cost of a larger image. Its benefit is a hypothesis until measured.

## 6. Hashing inside POST complete

Files up to 256 MiB are hashed in the request so a duplicate gets an immediate 200. That is about 0.46 s of CPU per 64 MiB on the only core. The delay to other requests was not measured. Changing it alters observable behavior, so it is not proposed now.

## 7. Unexplained waiting

**Since explained:** mostly parts read back from disk because the load generator uploaded them minutes earlier. See [RESULTS.md](RESULTS.md).

Random-content completions take 2-2.7 s at 20-40% CPU, against 0.9 s at 0.06/s. Compression is not the whole cause (one run without it was just as slow), and the disk counters showed about 80% idle or more. VM disk counters may hide host contention. Needs per-stage timing before any fix.

## Not worth changing

- **Chunk upload:** allocates almost nothing (0.1-0.4 MiB/s); earlier measurements showed its CPU is mostly kernel I/O.
- **GC:** at most 1% of time in the status and chunk baselines.

## Not measured

Linux/Docker behavior, native and kernel stacks (needs administrator rights), mixed workloads, real user files.
