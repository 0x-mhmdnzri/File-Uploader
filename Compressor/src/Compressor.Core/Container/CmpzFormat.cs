using System.Buffers.Binary;
using Compressor.Abstractions;
using Compressor.IO;

namespace Compressor.Container;

/// <summary>
/// Byte layout of a <c>.cmpz</c> container (version 1). All integers are little-endian.
/// <code>
/// file   := header block* 0xFF index footer
/// header := "CMPZ" u8 version u8 flags(0) u16 reserved(0) u32 blockSize u32 crc32c(header[0..12))      16 bytes
/// block  := u8 codecId u8 reserved(0) u16 reserved(0) u32 rawLen u32 storedLen u32 crc32c(raw) payload  16 + storedLen
/// index  := u64 blockOffset × blockCount   (offset of each block header from the start of the file)
/// footer := u64 indexOffset u64 originalLength u32 blockCount u32 crc32c(index ‖ footer[0..20)) "ZPMC"  32 bytes
/// </code>
/// Every block except the last holds exactly <c>blockSize</c> raw bytes, so the block holding byte
/// offset x is <c>x / blockSize</c>: random access needs one index lookup and one block decode.
/// Blocks are independent (no shared history), which is what allows parallel compression and
/// Range requests, at a small ratio cost versus one continuous stream.
/// </summary>
public static class CmpzFormat
{
    /// <summary>Current (and only) format version.</summary>
    public const byte Version = 1;

    internal const int HeaderSize = 16;
    internal const int BlockHeaderSize = 16;
    internal const int FooterSize = 32;
    internal const byte EndOfBlocks = 0xFF;

    internal static ReadOnlySpan<byte> HeaderMagic => "CMPZ"u8;
    internal static ReadOnlySpan<byte> FooterMagic => "ZPMC"u8;

    /// <summary>True when <paramref name="start"/> begins with a valid container header.</summary>
    public static bool HasHeader(ReadOnlySpan<byte> start) =>
        start.Length >= HeaderSize && start[..4].SequenceEqual(HeaderMagic) &&
        BinaryPrimitives.ReadUInt32LittleEndian(start[12..]) == Crc32C.Update(0, start[..12]);

    internal static void WriteHeader(Span<byte> h, int blockSize)
    {
        HeaderMagic.CopyTo(h);
        h[4] = Version;
        h[5] = 0;
        h[6] = h[7] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], (uint)blockSize);
        BinaryPrimitives.WriteUInt32LittleEndian(h[12..], Crc32C.Update(0, h[..12]));
    }

    /// <summary>Validates a header and returns its block size.</summary>
    internal static int ReadHeader(ReadOnlySpan<byte> h, DecompressionLimits limits)
    {
        if (!h[..4].SequenceEqual(HeaderMagic))
            throw DecodeErrors.Corrupt("Not a cmpz container.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(h[12..]) != Crc32C.Update(0, h[..12]))
            throw DecodeErrors.Corrupt("Container header checksum mismatch.");
        if (h[4] != Version)
            throw DecodeErrors.Corrupt($"Unsupported container version {h[4]}.");
        if (h[5] != 0 || h[6] != 0 || h[7] != 0)
            throw DecodeErrors.Corrupt("Reserved container header bits are set.");
        var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(h[8..]);
        if (blockSize is < 4096 or > 64 * 1024 * 1024)
            throw DecodeErrors.Corrupt($"Invalid container block size {blockSize}.");

        // A block's raw buffer plus its compressed buffer must fit the memory limit.
        if (3L * blockSize > limits.MaxMemoryBytes)
            throw DecodeErrors.LimitExceeded($"Block size {blockSize} needs more memory than MaxMemoryBytes ({limits.MaxMemoryBytes}).");
        return (int)blockSize;
    }

    internal static void WriteBlockHeader(Span<byte> h, CodecId codec, int rawLen, int storedLen, uint crc)
    {
        h[0] = (byte)codec;
        h[1] = 0;
        h[2] = h[3] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(h[4..], (uint)rawLen);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], (uint)storedLen);
        BinaryPrimitives.WriteUInt32LittleEndian(h[12..], crc);
    }

    /// <summary>Parsed block header.</summary>
    internal readonly record struct BlockHeader(IBlockCodec Codec, int RawLength, int StoredLength, uint Crc);

    internal static BlockHeader ReadBlockHeader(ReadOnlySpan<byte> h, int blockSize)
    {
        if (h[1] != 0 || h[2] != 0 || h[3] != 0)
            throw DecodeErrors.Corrupt("Reserved block header bits are set.");
        if (Codecs.CodecRegistry.Get((CodecId)h[0]) is not IBlockCodec codec)
            throw DecodeErrors.Corrupt($"Codec {h[0]} cannot be used in a container block.");
        var raw = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]);
        var stored = BinaryPrimitives.ReadUInt32LittleEndian(h[8..]);
        if (raw == 0 || raw > (uint)blockSize)
            throw DecodeErrors.Corrupt($"Invalid block raw size {raw}.");
        if (stored > (uint)codec.GetMaxCompressedLength((int)raw))
            throw DecodeErrors.Corrupt($"Block stored size {stored} exceeds the codec's bound.");
        return new BlockHeader(codec, (int)raw, (int)stored, BinaryPrimitives.ReadUInt32LittleEndian(h[12..]));
    }

    internal static void WriteFooter(Span<byte> f, long indexOffset, long originalLength, int blockCount, uint indexCrc)
    {
        BinaryPrimitives.WriteInt64LittleEndian(f, indexOffset);
        BinaryPrimitives.WriteInt64LittleEndian(f[8..], originalLength);
        BinaryPrimitives.WriteInt32LittleEndian(f[16..], blockCount);
        BinaryPrimitives.WriteUInt32LittleEndian(f[20..], Crc32C.Update(indexCrc, f[..20]));
        FooterMagic.CopyTo(f[24..]);
    }

    /// <summary>Parsed footer.</summary>
    internal readonly record struct Footer(long IndexOffset, long OriginalLength, int BlockCount, uint Crc);

    internal static Footer ReadFooter(ReadOnlySpan<byte> f)
    {
        if (!f[24..28].SequenceEqual(FooterMagic))
            throw DecodeErrors.Corrupt("Container footer is missing.");
        var indexOffset = BinaryPrimitives.ReadInt64LittleEndian(f);
        var length = BinaryPrimitives.ReadInt64LittleEndian(f[8..]);
        var count = BinaryPrimitives.ReadInt32LittleEndian(f[16..]);
        if (indexOffset < HeaderSize + 1 || length < 0 || count < 0)
            throw DecodeErrors.Corrupt("Container footer is invalid.");
        return new Footer(indexOffset, length, count, BinaryPrimitives.ReadUInt32LittleEndian(f[20..]));
    }

    /// <summary>The number of blocks a file of <paramref name="length"/> bytes has.</summary>
    internal static long BlockCountFor(long length, int blockSize) => (length + blockSize - 1) / blockSize;

    /// <summary>Checks footer fields against each other and the header (count matches length, sizes fit limits).</summary>
    internal static void ValidateFooter(Footer footer, int blockSize, DecompressionLimits limits)
    {
        if (footer.OriginalLength > limits.MaxOutputBytes)
            throw DecodeErrors.LimitExceeded($"Original size {footer.OriginalLength} exceeds MaxOutputBytes ({limits.MaxOutputBytes}).");
        if (footer.BlockCount != BlockCountFor(footer.OriginalLength, blockSize))
            throw DecodeErrors.Corrupt("Container block count does not match its length.");
        if (8L * footer.BlockCount > limits.MaxMemoryBytes)
            throw DecodeErrors.LimitExceeded("Container index is larger than MaxMemoryBytes.");
    }
}
