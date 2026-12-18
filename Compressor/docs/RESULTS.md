# Measured results

## Run 1 — Phase 1 codecs and the .cmpz container

| | |
|---|---|
| Commit | `ffb51d3` (measured on the working tree that was committed as ffb51d3; `RatioTable` itself was added in that commit) |
| Machine | Intel Xeon E5-2650 v2 @ 2.60 GHz, 8 logical CPUs, Windows Server 2025 (NT 10.0.26100), .NET 10.0.15 |
| Command | `dotnet bench/Compressor.Benchmarks/bin/Release/net10.0/Compressor.Benchmarks.dll table <files>` |
| Method | 1 warm-up, then 5 timed runs per cell; median with [min–max]. Single thread. Round trip verified before timing. MB = 10⁶ bytes of *original* data per second. In-memory streams (no disk I/O). |
| Not measured here | Peak working set and allocations (the BenchmarkDotNet classes measure those; not run yet). |

Corpus (not a standard corpus: none was downloaded on this machine, so the Silesia/Canterbury comparison is still to do):

| File | Bytes | What |
|------|-------|------|
| repo-text.txt | 1,031,291 | All tracked `*.cs`, `*.md`, `*.json`, `*.yml` of this repository, concatenated (English + Persian text, C#) |
| xml-dll.bin | 7,788,368 | `System.Private.Xml.dll` from the .NET 10.0.15 runtime (PE binary) |
| random-4m.bin | 4,194,304 | `/dev/urandom` bytes (incompressible) |

Baselines are `System.IO.Compression` (zlib-ng based `DeflateStream`; `BrotliStream`), used only in the benchmark project.

| File | Codec | Level | Size (bytes) | Ratio | bpb | Comp MB/s median [min–max] | Decomp MB/s median [min–max] |
|------|-------|-------|------|-------|-----|-----------|-------------|
| repo-text.txt | rle | 6 | 987,931 | 1.044 | 7.664 | 173.7 [139.8-233.4] | 633.3 [417.5-757.6] |
| repo-text.txt | huffman | 6 | 668,262 | 1.543 | 5.184 | 73.3 [69.0-103.3] | 38.5 [22.6-54.1] |
| repo-text.txt | lzss | 1 | 464,433 | 2.221 | 3.603 | 25.1 [17.1-31.2] | 214.1 [73.0-243.7] |
| repo-text.txt | lzss | 6 | 376,747 | 2.737 | 2.923 | 2.0 [1.7-2.2] | 173.4 [78.6-216.7] |
| repo-text.txt | lzss | 9 | 372,035 | 2.772 | 2.886 | 0.6 [0.5-0.7] | 176.6 [88.1-268.1] |
| repo-text.txt | deflate | 1 | 358,766 | 2.875 | 2.783 | 21.3 [18.5-26.9] | 79.4 [43.5-104.9] |
| repo-text.txt | deflate | 6 | 324,364 | 3.179 | 2.516 | 10.6 [9.9-11.2] | 132.1 [112.3-148.8] |
| repo-text.txt | deflate | 9 | 323,841 | 3.185 | 2.512 | 7.5 [6.5-7.7] | 74.9 [53.0-110.1] |
| repo-text.txt | cmpz auto | 6 | 324,437 | 3.179 | 2.517 | 5.8 [4.7-12.2] | 129.7 [122.6-134.6] |
| repo-text.txt | System DeflateStream | Optimal | 325,639 | 3.167 | 2.526 | 36.8 [35.7-37.2] | 310.4 [284.1-326.0] |
| repo-text.txt | System DeflateStream | Smallest | 321,970 | 3.203 | 2.498 | 16.7 [15.5-17.6] | 263.1 [248.0-285.9] |
| repo-text.txt | System Brotli | Smallest | 255,326 | 4.039 | 1.981 | 0.2 [0.2-0.2] | 89.0 [45.9-108.7] |
| xml-dll.bin | rle | 6 | 7,564,983 | 1.030 | 7.771 | 169.8 [143.3-176.5] | 590.5 [550.2-799.6] |
| xml-dll.bin | huffman | 6 | 5,871,883 | 1.326 | 6.031 | 88.0 [41.6-110.1] | 59.5 [42.1-65.8] |
| xml-dll.bin | lzss | 1 | 4,594,463 | 1.695 | 4.719 | 21.9 [15.2-29.6] | 101.1 [85.7-127.2] |
| xml-dll.bin | lzss | 6 | 4,247,468 | 1.834 | 4.363 | 3.5 [3.1-3.6] | 167.6 [136.8-204.1] |
| xml-dll.bin | lzss | 9 | 4,166,991 | 1.869 | 4.280 | 0.3 [0.2-0.3] | 211.6 [151.5-215.3] |
| xml-dll.bin | deflate | 1 | 3,611,968 | 2.156 | 3.710 | 26.6 [25.6-28.4] | 95.8 [86.4-98.6] |
| xml-dll.bin | deflate | 6 | 3,447,532 | 2.259 | 3.541 | 10.2 [9.6-10.8] | 101.7 [96.2-104.9] |
| xml-dll.bin | deflate | 9 | 3,440,017 | 2.264 | 3.533 | 4.8 [4.4-5.0] | 90.3 [76.4-103.2] |
| xml-dll.bin | cmpz auto | 6 | 3,450,669 | 2.257 | 3.544 | 8.6 [8.3-9.8] | 72.6 [63.6-98.1] |
| xml-dll.bin | System DeflateStream | Optimal | 3,543,534 | 2.198 | 3.640 | 20.4 [20.0-26.8] | 153.8 [141.1-177.6] |
| xml-dll.bin | System DeflateStream | Smallest | 3,425,116 | 2.274 | 3.518 | 9.7 [8.8-9.8] | 198.6 [131.0-237.7] |
| xml-dll.bin | System Brotli | Smallest | 2,860,107 | 2.723 | 2.938 | 0.2 [0.1-0.2] | 90.4 [30.6-105.9] |
| random-4m.bin | rle | 6 | 4,194,465 | 1.000 | 8.000 | 151.8 [133.0-193.5] | 1355.5 [245.5-1775.5] |
| random-4m.bin | huffman | 6 | 4,194,465 | 1.000 | 8.000 | 233.7 [175.6-316.5] | 1834.6 [1365.8-2042.2] |
| random-4m.bin | lzss | 1 | 4,194,387 | 1.000 | 8.000 | 11.1 [9.7-15.8] | 777.2 [461.5-954.3] |
| random-4m.bin | lzss | 6 | 4,194,387 | 1.000 | 8.000 | 5.2 [4.1-6.5] | 756.9 [183.5-810.4] |
| random-4m.bin | lzss | 9 | 4,194,387 | 1.000 | 8.000 | 2.4 [2.1-2.6] | 1019.1 [341.5-1108.7] |
| random-4m.bin | deflate | 1 | 4,194,628 | 1.000 | 8.001 | 18.2 [16.8-19.3] | 854.2 [717.6-1557.0] |
| random-4m.bin | deflate | 6 | 4,194,628 | 1.000 | 8.001 | 19.4 [15.0-19.7] | 1369.2 [1138.1-1808.3] |
| random-4m.bin | deflate | 9 | 4,194,628 | 1.000 | 8.001 | 12.5 [10.0-18.9] | 902.1 [709.6-995.9] |
| random-4m.bin | cmpz auto | 6 | 4,194,449 | 1.000 | 8.000 | 260.0 [217.1-279.4] | 519.5 [481.9-554.2] |
| random-4m.bin | System DeflateStream | Optimal | 4,195,589 | 1.000 | 8.002 | 22.2 [14.6-23.1] | 1005.9 [686.2-1518.3] |
| random-4m.bin | System DeflateStream | Smallest | 4,195,584 | 1.000 | 8.002 | 12.7 [11.0-16.1] | 1624.5 [139.5-1857.9] |
| random-4m.bin | System Brotli | Smallest | 4,194,320 | 1.000 | 8.000 | 0.7 [0.6-0.8] | 436.7 [427.2-460.7] |

### What the numbers say

- **Ratio.** Our DEFLATE level 6 is within 0.8 % of System `SmallestSize` on text (324,364 vs 321,970 bytes)
  and 0.7 % on the DLL (3,447,532 vs 3,425,116), and smaller than System `Optimal` on both. Brotli (a much larger
  model and window) is 21 % smaller on text and 17 % smaller on the DLL; matching it needs the Phase 3–6 codecs.
- **Container cost.** `.cmpz auto` is 73 bytes larger than one DEFLATE stream on text and 3,137 bytes (0.09 %)
  on the DLL: the price of independent 1 MiB blocks (random access and parallelism).
- **Random data.** `auto` stores every block: +145 bytes (16-byte header, 4 × 16-byte block headers, end marker, 4 × 8-byte index, 32-byte footer) and 260 MB/s
  compress, since no block is DEFLATE-encoded. Raw `deflate` grows by 324 bytes (stored blocks).
- **Speed is the weak side.** DEFLATE compresses at 10–11 MB/s at level 6 vs System's 20–37 MB/s (`Optimal`),
  and decompresses at 75–130 MB/s vs 150–310 MB/s. `.cmpz auto` compression is slower than raw `deflate` and
  noisier (5.8 [4.7–12.2] MB/s on text); a likely cause is per-block encoder allocation (about 0.5 MB of
  buffers and hash tables each block), not yet profiled. Planned: reuse encoder/decoder state across blocks,
  then profile the match loop.
- **LZSS levels 6–9 are pathologically slow** (0.3–3.5 MB/s): deep hash chains over a 1–8 MiB window. Use level
  1–3 or DEFLATE until the BT4 finder lands. The uploader never uses LZSS (`auto` picks DEFLATE).
- **Huffman decode** at 38–60 MB/s is slow for a single-table decoder; not profiled yet.
