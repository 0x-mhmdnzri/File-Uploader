# Compressor

A from-scratch lossless compression library for .NET 10 (`Compressor.Core`, no dependencies), built
to compress files stored by the File-Uploader service and decompress them when they are served.

> **Status: Phase 1 + container.** Implemented: `stored`, `rle`, `huffman`, `lzss`, `deflate` (with
> gzip/zlib wrappers, interoperable with zlib/System.IO.Compression) and the `.cmpz` container with
> auto mode and random access. The File-Uploader WebApi stores uploads as `.cmpz`. Later phases (range
> coder, FSE, BWT, LZMA-class, PPM, context mixing, BT4 match finder, dedup/FastCDC) are not
> implemented yet. Measured figures: [docs/RESULTS.md](docs/RESULTS.md).

## Quick start

```powershell
./build.ps1          # restore, format check, Release build (warnings = errors), tests
./build.ps1 -Slow    # also the slow tests (multi-GB streams)
```

```bash
./build.sh [--slow]
```

CLI:

```text
cmp codecs
cmp compress   <codec> <in> <out>          raw codec stream
cmp decompress <codec> <in> <out>
cmp pack   <in> <out.cmpz> [--codec auto|<name>] [--level 1-9]
cmp unpack <in.cmpz> <out>
```

Ratio/throughput table (writes the Markdown rows used in RESULTS.md):

```bash
dotnet run -c Release --project bench/Compressor.Benchmarks -- table <file>...
```

## Layout

| Path | Contents |
|------|----------|
| `src/Compressor.Core/Abstractions` | `ICodec`, `IBlockCodec`, `CodecId`, `CompressionOptions`, `DecompressionLimits`, `DecodeErrors` |
| `src/Compressor.Core/{IO,Entropy,Modeling,Transforms,Match,Codecs,Container,Dedup}` | Algorithms, added phase by phase |
| `src/Compressor.Cli` | `cmp` command-line tool |
| `tests/Compressor.Tests` | xUnit + FsCheck: round-trip corpus, properties, malformed input, golden files |
| `bench/Compressor.Benchmarks` | BenchmarkDotNet + corpus runner; baselines live only here |
| `docs/` | [ALGORITHMS.md](docs/ALGORITHMS.md), [FORMAT.md](docs/FORMAT.md), [RESULTS.md](docs/RESULTS.md) |

## Honest limits

- **No lossless algorithm shrinks every input.** There are 2ⁿ inputs of n bits but fewer than 2ⁿ
  shorter outputs (pigeonhole principle), so some inputs must stay the same size or grow.
- **Already-compressed data does not shrink.** JPEG, PNG, MP4, ZIP, DOCX, GZIP and 7z are close to
  random from a codec's point of view. The container stores such blocks unchanged (`stored`), so the
  worst case is the small framing overhead documented in FORMAT.md.
- **Context mixing is slow.** The highest-ratio codecs (PPM, context mixing) are expected to run well
  under 10 MB/s. They suit small text-heavy files, not multi-GB uploads.

## Error contract

Decoders treat input as hostile. Every bad stream ends in `InvalidDataException`; never an index,
overflow or null-reference exception, an endless loop, or an unbounded allocation.
`DecodeErrors.GetFailure(ex)` tells corruption (`Corrupt`) apart from a decompression-bomb guard
(`LimitExceeded`, from `DecompressionLimits.MaxOutputBytes` / `MaxMemoryBytes`).
