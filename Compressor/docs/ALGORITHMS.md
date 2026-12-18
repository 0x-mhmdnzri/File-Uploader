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
| 1 | RLE | 1 | Done |
| 2 | Canonical Huffman (order 0) | 1 | Done |
| 3 | LZSS (hash chain, lazy) | 2 | Done. **BT4 match finder deferred to Phase 3** (with the range coder that needs it) |
| 4 | DEFLATE + gzip/zlib wrappers | 2 | Done, interoperable both ways with zlib / System.IO.Compression |
| — | `.cmpz` container, auto mode, parallel blocks | 7 | Done early (needed by the uploader). SHA-256 dedup is done in the WebApi; FastCDC is not implemented |
| — | Binary arithmetic coder, range coder | 3 | Planned |
| — | tANS / FSE | 3 | Planned |
| 5 | BWT (SA-IS) + MTF + RLE0 + entropy | 4 | Planned |
| 6 | LZMA-class with optimal parsing | 5 | Planned |
| 7 | PPM | 6 | Planned |
| 8 | Context mixing (own model, not a port of GPL lpaq/paq) | 6 | Planned |

## Shared building blocks

**Bit I/O.** DEFLATE packs bits LSB-first, so `LsbBitWriter` keeps a 64-bit accumulator and flushes 32 bits at a
time; `LsbBitReader` refills with one 8-byte load when 8 bytes remain. Reading past the end yields zero bits for
peeking (so a table lookup near the end works) but consuming them throws `Corrupt`, which is how truncation is
detected. MSB-first variants exist for later codecs.

**Checksums.** CRC-32 (gzip, zip) uses slicing-by-8 tables. CRC-32C (container blocks) uses the SSE4.2/ARMv8
instruction when present and a slicing table otherwise; tests check both give the same results. Adler-32 (zlib)
defers the modulo for 5552 bytes, the largest run that cannot overflow 32 bits.

**Length-limited Huffman.** Plain Huffman can produce codes longer than the format allows (15 bits in DEFLATE,
7 for its code-length alphabet). Package-merge builds optimal lengths under the limit directly: it repeatedly
pairs the cheapest items ("packages") level by level and takes the 2n − 2 cheapest at the end; each symbol's
length is the number of times it was taken. Codes are then assigned canonically (shorter codes first, ties by
symbol), so only lengths need to be transmitted. The decoder is a single 2^maxBits table of `symbol << 4 | length`.

**Hash-chain match finder.** A hash of the next 4 bytes indexes `head[]`; `prev[]` links earlier positions with
the same hash. Search effort per level follows the shape of zlib's table (chain depth / nice length / lazy):

| Level | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 |
|---|---|---|---|---|---|---|---|---|---|
| Chain depth | 4 | 8 | 16 | 16 | 32 | 128 | 256 | 1024 | 4096 |
| Nice length | 8 | 16 | 32 | 32 | 64 | 128 | 258 | 258 | 258 |
| Lazy | no | no | no | yes | yes | yes | yes | yes | yes |

Lazy matching: when position p has a match, also try p + 1; if that one is longer, emit a literal and take it.
Match length comparison XORs 8 bytes at a time and counts trailing zero bits.

## RLE

Runs of 3+ equal bytes become 2 bytes; literals cost 1 extra byte per 128. Useful only for data with long runs
(bitmaps, zero-filled regions); text and binaries barely change (measured ratio 1.03–1.04).

## Order-0 Huffman

Codes each byte by its own frequency, ignoring context. It captures skewed byte distributions (ASCII text) but not
repeats. Each 128 KiB block carries its own 128-byte length table.

## LZSS

LZ77 with a flag bit per token and byte-aligned literals/varints, no entropy coding. Its window (64 KiB at
levels 1–3, 1 MiB at 4–6, 8 MiB at 7–9, reduced to fit `MemoryBudgetBytes`) can be far larger than DEFLATE's
32 KiB, which helps on data whose repeats are far apart. A match is only taken if it is shorter than the literals
it replaces (`len ≥ 2 + varint size of the distance`). Measured: it compresses less than DEFLATE on text and
binaries because it has no entropy stage, and levels 6–9 are very slow (0.3–3.5 MB/s on our corpus) because a deep
hash chain over a multi-megabyte window visits many candidates. A binary-tree (BT4) finder is the planned fix.

## DEFLATE

Tokens come from the hash-chain finder over a 32 KiB window. Each chunk of up to 65,535 input bytes becomes one
block, and the encoder computes the **exact** bit cost of all three block types (stored, fixed Huffman, dynamic
Huffman with package-merge lengths and RLE-coded length tables) and writes the cheapest. The encoder holds one
chunk of lookahead so it knows which block is final. Every tree gets at least two used symbols so that strict
decoders (including ours) accept it.

## .cmpz container

Independent blocks trade a little ratio (each block restarts the DEFLATE window) for three things the uploader
needs: random access for HTTP Range (decode one block), parallel compression, and bounded memory regardless of
file size. Auto mode avoids wasting CPU on data that will not shrink: it sniffs magic numbers of compressed formats
on the first block, then stores any block whose byte entropy (computed in Q16 fixed point, so every machine makes
the same choice) is at least 7.95 bits/byte. Measured cost of independence on our text sample: 324,437 bytes in
the container vs 324,364 bytes as one DEFLATE stream at level 6 (1 MiB blocks).
