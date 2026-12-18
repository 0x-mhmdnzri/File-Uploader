# Algorithms and design decisions

Each codec gets a section here *before* it is implemented: the theory (why it compresses), the
parameters each level maps to, the memory it needs, and its edge cases.

## Why compression works at all

A compressor is a model plus a coder. The model assigns a probability *p* to what comes next; an
ideal coder spends −log₂ *p* bits on it. Compression is only as good as the model's predictions:
the coder can get within a fraction of a bit of the model's entropy, never below it.

Lossless compression cannot shrink every input. There are 2ⁿ distinct n-bit inputs but only
2ⁿ − 1 bit strings shorter than n bits, so at least one input cannot shrink (pigeonhole principle).
Real codecs win by spending fewer bits on likely inputs (text, structured data) and slightly more on
unlikely ones (random or already-compressed data). The container caps that loss with a `stored`
fallback.

## Design decisions (Phase 0)

| Decision | Choice | Why |
|----------|--------|-----|
| Core abstraction | `ICodec` (streams) + optional `IBlockCodec` (spans) | Streams keep memory bounded for multi-GB files; spans give the container an allocation-free path for its independent blocks. The interface is called once per stream or block, so its virtual dispatch never sits in a per-byte loop. |
| Errors | Always `InvalidDataException`; kind via `DecodeErrors.GetFailure` | The spec requires that exact type, and it is `sealed`, so the failure kind (`Corrupt` / `LimitExceeded`) is stored in `Exception.Data` instead of a subclass. |
| Limits | `DecompressionLimits.MaxOutputBytes` (default 4 GiB) and `MaxMemoryBytes` (default 64 MiB) | Decompression-bomb defense: a decoder checks the header's declared memory and every write against these before acting. The uploader knows each file's original size and passes exactly that. |
| Encoder memory | `CompressionOptions.MemoryBudgetBytes`, default 64 MiB | The uploader's slim container is limited to 256 MiB in total. A codec that cannot fit the budget refuses instead of exceeding it. |
| Determinism | No floating point in any format or model, no `HashCode`, no `Dictionary` iteration order | The same input and options must give byte-identical output on every OS and CPU. |
| Dependencies | None in Core (enforced by a build target) | Baselines (Brotli, Zstd) live only in the benchmark project. |

## Codecs

| # | Codec | Stage | Status |
|---|-------|-------|--------|
| 0 | Stored | — | Done: copy with limit checks |
| 1 | RLE | 1 | Planned |
| 2 | Canonical Huffman | 1 | Planned |
| 3 | LZSS (hash chain, lazy; then BT4) | 2 | Planned |
| 4 | DEFLATE + gzip/zlib wrappers | 2 | Planned |
| — | Binary arithmetic coder, range coder | 3 | Planned |
| — | tANS / FSE | 3 | Planned |
| 5 | BWT (SA-IS) + MTF + RLE0 + entropy | 4 | Planned |
| 6 | LZMA-class with optimal parsing | 5 | Planned |
| 7 | PPM | 6 | Planned |
| 8 | Context mixing | 6 | Planned |
| — | SHA-256 dedup, FastCDC, `.cmpz` container, auto mode | 7 | Planned |
