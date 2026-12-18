# Stream formats

Byte-level specification of every format `Compressor.Core` writes. A decoder for every released
version is kept forever; changing a format means bumping its version.

## Conventions

- Multi-byte integers are **little-endian** unless a section says otherwise (DEFLATE bit order is
  defined by RFC 1951).
- Codec identifiers (`CodecId`) are a single byte. Released values are never reused:

| Value | Codec |
|-------|-------|
| 0 | stored |
| 1 | rle |
| 2 | huffman |
| 3 | lzss |
| 4 | deflate |
| 5 | bwt |
| 6 | lzma |
| 7 | ppm |
| 8 | cm (context mixing) |

- A raw codec stream has no magic number or checksum of its own; the `.cmpz` container adds magic,
  version, codec id, sizes and per-block checksums.

## stored (id 0)

The payload is the original bytes, unchanged. Length is given by the enclosing frame.

## Framed block codecs: rle (id 1), huffman (id 2)

Blocks of at most 128 KiB, each independent:

```
stream := block* 0x00
block  := 0x01 u32 rawLen raw[rawLen]                           (stored)
        | 0x02 u32 rawLen u32 payloadLen payload[payloadLen]    (coded)
```

`rawLen` is 1..131072; a decoder rejects larger values before allocating. A block is stored whenever coding
would not shrink it, so the worst case is `n + 5·ceil(n / 131072) + 1` bytes.

**rle payload** (PackBits-style): a control byte `c`, then for `c` in 0..127, `c + 1` literal bytes; for `c` in
128..255, one byte repeated `c − 125` times (3..130). The payload must decode to exactly `rawLen` bytes.

**huffman payload**: 128 bytes of 4-bit code lengths (symbol `2k` in the low nibble of byte `k`, `2k + 1` in
the high nibble; 0 = unused, maximum 15), then the canonical codes packed LSB-first with each code's bits
most-significant first (the DEFLATE convention), zero-padded to a byte. Code lengths must form a complete
prefix code; one used symbol has length 1. Over-subscribed or incomplete codes are rejected.

## lzss (id 3)

```
stream  := u8 version(=1)  u8 windowLog(10..26)  block* 0x00
block   := 0x01 u32 rawLen raw[rawLen]                           (stored)
         | 0x02 u32 rawLen u32 payloadLen payload[payloadLen]    (coded)
payload := (flags token{1..8})*      flags bit i (LSB first) = 1 → token i is a match
token   := literal byte | varint(len − 4) varint(dist − 1)
varint  := LEB128, at most 4 bytes
```

Blocks hold at most 256 KiB. Matches are 4..1024 bytes and may reach back into earlier blocks, up to
`2^windowLog` bytes. A decoder rejects distances beyond the window or beyond the data produced so far, a
window that does not fit `MaxMemoryBytes` (window + 2 × 256 KiB), and trailing bytes.

## deflate (id 4), gzip, zlib

`deflate` is a raw RFC 1951 stream. `GzipFormat` writes RFC 1952 (MTIME 0, OS 255, no optional fields) and
reads multi-member files, skipping FEXTRA/FNAME/FCOMMENT/FHCRC and checking CRC-32 and ISIZE. `ZlibFormat`
writes RFC 1950 with CMF `0x78` and reads any valid header except a preset dictionary (FDICT), checking Adler-32.

The decoder is strict: it rejects block type 3, stored-length mismatches, over-subscribed or incomplete
code-length/literal/distance codes (except the single-code case RFC 1951 allows), a missing end-of-block code,
lengths 286–287 and distances 30–31, distances beyond the data produced, and an output beyond
`MaxOutputBytes`. Output of the encoder is decodable by zlib and `System.IO.Compression`, and vice versa
(tested both ways).

## .cmpz container (version 1)

```
file   := header block* 0xFF index footer
header := "CMPZ" u8 version(=1) u8 flags(=0) u16 reserved(=0) u32 blockSize u32 crc32c(header[0..12))     16 bytes
block  := u8 codecId u8 reserved(=0) u16 reserved(=0) u32 rawLen u32 storedLen u32 crc32c(raw) payload  16 + storedLen
index  := u64 blockOffset × blockCount       (file offset of each block header)
footer := u64 indexOffset u64 originalLength u32 blockCount u32 crc32c(index ‖ footer[0..20)) "ZPMC"      32 bytes
```

- `blockSize` is 4096..64 MiB. Every block except the last holds exactly `blockSize` raw bytes, so byte `x`
  lives in block `x / blockSize`. `blockCount = ceil(originalLength / blockSize)`; an empty file has no blocks.
- Each block's payload is one complete, independent block-codec stream (no history shared between blocks).
  `codecId` 0 means the payload is the raw bytes (`storedLen == rawLen`).
- `crc32c(raw)` is the CRC-32C (Castagnoli) of the block's decoded bytes and is verified on every read.
- A reader validates the header checksum, the footer checksum, that `indexOffset` follows the `0xFF` marker,
  that the index offsets are increasing and consistent with the stored lengths, and that the footer is the
  last 32 bytes. Trailing data is rejected.
- A decoder refuses a `blockSize` with `3 × blockSize > MaxMemoryBytes`.

Writers choose a codec per block. In `auto` mode the first block is sniffed for already-compressed formats
(JPEG, PNG, GIF, WebP, ZIP, gzip, bzip2, xz, 7z, RAR, zstd, ISO-BMFF/MP4, Matroska, MP3, Ogg, FLAC, PDF);
if it matches, every block is stored. Otherwise a block whose order-0 byte entropy is at least 7.95 bits/byte
(Q16 fixed point, so the decision is identical on every machine) is stored and the rest use `deflate`. Any
block that does not shrink is stored.
