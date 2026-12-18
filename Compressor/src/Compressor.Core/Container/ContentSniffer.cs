using System.Numerics;

namespace Compressor.Container;

/// <summary>
/// Decides, cheaply and deterministically, whether data is worth compressing. Used by the
/// container's auto mode to skip CPU work on data that will not shrink.
/// </summary>
public static class ContentSniffer
{
    /// <summary>
    /// Blocks whose order-0 entropy is at least this many bits per byte (Q16 fixed point: 7.95) are
    /// stored without trying a codec. Random and already-compressed data sit at 7.99+; text is 4–5.
    /// </summary>
    internal const long IncompressibleEntropyQ16 = (long)(7.95 * 65536);

    /// <summary>
    /// True when <paramref name="start"/> begins with the signature of a format that is already
    /// compressed: JPEG, PNG, GIF, WebP, ZIP (and DOCX/XLSX/JAR/APK), gzip, bzip2, xz, 7z, RAR, zstd,
    /// MP4/MOV/HEIC, Matroska/WebM, MP3, Ogg, FLAC, PDF.
    /// </summary>
    public static bool LooksAlreadyCompressed(ReadOnlySpan<byte> start)
    {
        return StartsWith(start, [0xFF, 0xD8, 0xFF])                                  // JPEG
            || StartsWith(start, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])     // PNG
            || StartsWith(start, "GIF8"u8)                                             // GIF (LZW)
            || (StartsWith(start, "RIFF"u8) && start.Length >= 12 && start[8..12].SequenceEqual("WEBP"u8))
            || StartsWith(start, [0x50, 0x4B, 0x03, 0x04])                             // ZIP, DOCX, XLSX, JAR
            || StartsWith(start, [0x1F, 0x8B])                                         // gzip
            || StartsWith(start, "BZh"u8)                                              // bzip2
            || StartsWith(start, [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00])                 // xz
            || StartsWith(start, [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C])                 // 7z
            || StartsWith(start, "Rar!\x1A\x07"u8)                                     // RAR
            || StartsWith(start, [0x28, 0xB5, 0x2F, 0xFD])                             // zstd
            || (start.Length >= 8 && start[4..8].SequenceEqual("ftyp"u8))              // MP4, MOV, HEIC, AVIF
            || StartsWith(start, [0x1A, 0x45, 0xDF, 0xA3])                             // Matroska, WebM
            || StartsWith(start, "ID3"u8) || StartsWith(start, [0xFF, 0xFB])           // MP3
            || StartsWith(start, "OggS"u8)
            || StartsWith(start, "fLaC"u8)
            || StartsWith(start, "%PDF"u8);
    }

    /// <summary>
    /// Order-0 entropy of <paramref name="data"/> in bits per byte, Q16 fixed point (65536 = 1 bit).
    /// H = log₂ n − (1/n) Σ cᵢ log₂ cᵢ. Integer arithmetic only, so every machine makes the same
    /// decision and the container output stays deterministic.
    /// </summary>
    public static long EntropyQ16(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return 0;
        Span<int> hist = stackalloc int[256];
        foreach (var b in data)
            hist[b]++;
        long sum = 0;
        foreach (var c in hist)
        {
            if (c > 1)
                sum += c * Log2Q16((uint)c);
        }

        return Log2Q16((uint)data.Length) - (sum / data.Length);
    }

    /// <summary>log₂ x in Q16 fixed point, by repeated squaring of the normalized mantissa.</summary>
    internal static long Log2Q16(uint x)
    {
        var ip = BitOperations.Log2(x);
        var m = ((ulong)x << 31) >> ip; // mantissa in [2^31, 2^32), i.e. [1, 2) in Q31
        long frac = 0;
        for (var i = 15; i >= 0; i--)
        {
            m = (m * m) >> 31; // square: [1, 4) in Q31
            if (m >= 1UL << 32)
            {
                m >>= 1;
                frac |= 1L << i;
            }
        }

        return ((long)ip << 16) | frac;
    }

    private static bool StartsWith(ReadOnlySpan<byte> data, ReadOnlySpan<byte> prefix) =>
        data.Length >= prefix.Length && data[..prefix.Length].SequenceEqual(prefix);
}
