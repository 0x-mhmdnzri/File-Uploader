using Compressor.Abstractions;
using Compressor.Entropy;
using Compressor.IO;

namespace Compressor.Codecs;

/// <summary>
/// Order-0 canonical Huffman coding of bytes, one code per 128 KiB block.
/// </summary>
/// <remarks>
/// <para>
/// Why it compresses: it spends fewer bits on frequent byte values. "Order-0" means it looks at each
/// byte alone, so it captures skewed byte distributions (ASCII text uses ~60 of 256 values) but not
/// repeats; an LZ stage in front captures those (that is DEFLATE).
/// </para>
/// <para>
/// Payload: 128 bytes of 4-bit code lengths (symbol 2k in the low nibble of byte k, 2k+1 in the high
/// nibble; 0 = unused, maximum 15), then the codes, LSB-first with each code's bits most-significant
/// first (DEFLATE convention), zero-padded to a byte.
/// </para>
/// </remarks>
public sealed class HuffmanCodec : FramedBlockCodec
{
    private const int LengthTableBytes = 128;

    /// <summary>Shared instance; the codec is stateless.</summary>
    public static HuffmanCodec Instance { get; } = new();

    /// <inheritdoc />
    public override CodecId Id => CodecId.Huffman;

    /// <inheritdoc />
    public override string Name => "huffman";

    /// <inheritdoc />
    protected override int MaxBlockSize => 128 * 1024;

    /// <inheritdoc />
    protected override int EncodeBlock(ReadOnlySpan<byte> src, Span<byte> dst, CompressionOptions options)
    {
        Span<int> freq = stackalloc int[256];
        foreach (var b in src)
            freq[b]++;

        Span<byte> lengths = stackalloc byte[256];
        HuffmanBuilder.BuildLengths(freq, lengths, 15);

        // Exact size first: no point encoding a block that cannot beat storing it.
        long bits = 0;
        for (var s = 0; s < 256; s++)
            bits += (long)freq[s] * lengths[s];
        var size = LengthTableBytes + (int)((bits + 7) >> 3);
        if (size > dst.Length)
            return -1;

        for (var k = 0; k < LengthTableBytes; k++)
            dst[k] = (byte)(lengths[2 * k] | (lengths[(2 * k) + 1] << 4));

        Span<ushort> codes = stackalloc ushort[256];
        HuffmanBuilder.AssignReversedCodes(lengths, codes);

        using var writer = new LsbBitWriter(null, size);
        foreach (var b in src)
            writer.WriteBits(codes[b], lengths[b]);
        writer.Finish();
        writer.WrittenSpan.CopyTo(dst[LengthTableBytes..]);
        return LengthTableBytes + writer.WrittenSpan.Length;
    }

    /// <inheritdoc />
    protected override void DecodeBlock(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        if (src.Length < LengthTableBytes)
            throw DecodeErrors.Corrupt("Huffman block is missing its length table.");

        Span<byte> lengths = stackalloc byte[256];
        for (var k = 0; k < LengthTableBytes; k++)
        {
            lengths[2 * k] = (byte)(src[k] & 15);
            lengths[(2 * k) + 1] = (byte)(src[k] >> 4);
        }

        var decoder = new HuffmanDecoder();
        if (!decoder.Build(lengths, allowSingleIncomplete: true))
            throw DecodeErrors.Corrupt("Invalid Huffman code lengths.");

        var bits = src[LengthTableBytes..].ToArray();
        var reader = new LsbBitReader(bits, 0, bits.Length);
        for (var i = 0; i < dst.Length; i++)
            dst[i] = (byte)decoder.Decode(reader);
    }
}
