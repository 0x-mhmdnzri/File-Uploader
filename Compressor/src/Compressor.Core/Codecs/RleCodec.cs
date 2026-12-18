using Compressor.Abstractions;

namespace Compressor.Codecs;

/// <summary>
/// Run-length encoding (PackBits-style control bytes inside <see cref="FramedBlockCodec"/> frames).
/// </summary>
/// <remarks>
/// <para>
/// Why it compresses: a run of n identical bytes becomes 2 bytes. It only helps data with long runs
/// (bitmaps, zero-filled regions, sparse files); text and binaries have few runs.
/// </para>
/// <para>
/// Payload: a control byte c, then
/// c in 0..127 → c+1 literal bytes follow;
/// c in 128..255 → the next byte repeats c−125 times (3..130).
/// Inside a block, literals cost 1 extra byte per 128, so random data would grow by ~0.8 %. The frame
/// stores such blocks raw instead, which bounds expansion to 5 bytes per 128 KiB block plus 1.
/// </para>
/// </remarks>
public sealed class RleCodec : FramedBlockCodec
{
    private const int MinRun = 3, MaxRun = 130, MaxLiterals = 128;

    /// <summary>Shared instance; the codec is stateless.</summary>
    public static RleCodec Instance { get; } = new();

    /// <inheritdoc />
    public override CodecId Id => CodecId.Rle;

    /// <inheritdoc />
    public override string Name => "rle";

    /// <inheritdoc />
    protected override int MaxBlockSize => 128 * 1024;

    /// <inheritdoc />
    protected override int EncodeBlock(ReadOnlySpan<byte> src, Span<byte> dst, CompressionOptions options)
    {
        int i = 0, o = 0, litStart = 0;
        while (i < src.Length)
        {
            var run = 1;
            while (i + run < src.Length && run < MaxRun && src[i + run] == src[i])
                run++;

            if (run >= MinRun)
            {
                if (!FlushLiterals(src, litStart, i, dst, ref o) || o + 2 > dst.Length)
                    return -1;
                dst[o++] = (byte)(run + 125);
                dst[o++] = src[i];
                i += run;
                litStart = i;
            }
            else
            {
                i += run;
            }
        }

        return FlushLiterals(src, litStart, src.Length, dst, ref o) ? o : -1;
    }

    /// <inheritdoc />
    protected override void DecodeBlock(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        int i = 0, o = 0;
        while (i < src.Length)
        {
            int c = src[i++];
            if (c < 128)
            {
                var n = c + 1;
                if (n > src.Length - i || n > dst.Length - o)
                    throw DecodeErrors.Corrupt("RLE literal run overflows its block.");
                src.Slice(i, n).CopyTo(dst[o..]);
                i += n;
                o += n;
            }
            else
            {
                var n = c - 125;
                if (i >= src.Length || n > dst.Length - o)
                    throw DecodeErrors.Corrupt("RLE repeat overflows its block.");
                dst.Slice(o, n).Fill(src[i++]);
                o += n;
            }
        }

        if (o != dst.Length)
            throw DecodeErrors.Corrupt("RLE block is shorter than its declared size.");
    }

    private static bool FlushLiterals(ReadOnlySpan<byte> src, int from, int to, Span<byte> dst, ref int o)
    {
        while (from < to)
        {
            var n = Math.Min(MaxLiterals, to - from);
            if (o + 1 + n > dst.Length)
                return false;
            dst[o++] = (byte)(n - 1);
            src.Slice(from, n).CopyTo(dst[o..]);
            o += n;
            from += n;
        }

        return true;
    }
}
