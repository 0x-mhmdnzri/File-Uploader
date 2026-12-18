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

- A raw codec stream has no magic number or checksum of its own; the `.cmpz` container (Stage 7)
  adds magic, version, codec id, sizes and per-block checksums.

## stored (id 0)

The payload is the original bytes, unchanged. Length is given by the enclosing frame.
