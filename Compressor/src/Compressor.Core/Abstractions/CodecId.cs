namespace Compressor.Abstractions;

/// <summary>
/// Identifies a codec inside a container stream. The numeric value is written to disk, so a value is
/// never reused or renumbered once released; new codecs take new values.
/// </summary>
public enum CodecId : byte
{
    /// <summary>Bytes copied unchanged. The fallback when nothing shrinks the data.</summary>
    Stored = 0,

    /// <summary>Run-length encoding with an escape scheme.</summary>
    Rle = 1,

    /// <summary>Order-0 canonical Huffman.</summary>
    Huffman = 2,

    /// <summary>LZ77/LZSS with a hash-chain or binary-tree match finder.</summary>
    Lzss = 3,

    /// <summary>RFC 1951 DEFLATE.</summary>
    Deflate = 4,

    /// <summary>Burrows–Wheeler block sorting + MTF + zero-run RLE + entropy coder.</summary>
    Bwt = 5,

    /// <summary>LZMA-class modeled LZ with a range coder (own format, not .xz/.7z compatible).</summary>
    Lzma = 6,

    /// <summary>PPMd-style prediction by partial matching.</summary>
    Ppm = 7,

    /// <summary>lpaq/PAQ-style context mixing.</summary>
    ContextMixing = 8,
}
