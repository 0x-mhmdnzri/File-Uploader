using System.Buffers;
using System.Buffers.Binary;
using Compressor.Abstractions;

namespace Compressor.Codecs;

/// <summary>
/// Frame layout shared by the block codecs that have no state between blocks (RLE, Huffman):
/// <code>
/// stream := block* 0x00
/// block  := 0x01 u32 rawLen  raw[rawLen]                          (stored)
///         | 0x02 u32 rawLen  u32 payloadLen  payload[payloadLen]  (coded)
/// </code>
/// Integers are little-endian. rawLen is 1..<see cref="MaxBlockSize"/>. A block is stored whenever
/// coding would not make it smaller, so the worst case is the input plus 5 bytes per block plus 1.
/// </summary>
public abstract class FramedBlockCodec : IBlockCodec
{
    private const byte KindEnd = 0, KindStored = 1, KindCoded = 2;

    /// <inheritdoc />
    public abstract CodecId Id { get; }

    /// <inheritdoc />
    public abstract string Name { get; }

    /// <summary>Largest raw block. The decoder rejects bigger declared sizes before allocating.</summary>
    protected abstract int MaxBlockSize { get; }

    /// <summary>
    /// Codes <paramref name="src"/> into <paramref name="dst"/>. Returns the bytes written,
    /// or −1 when the result would not fit (the block is then stored). Must be deterministic.
    /// </summary>
    protected abstract int EncodeBlock(ReadOnlySpan<byte> src, Span<byte> dst, CompressionOptions options);

    /// <summary>
    /// Decodes payload <paramref name="src"/> into exactly <paramref name="dst"/>.Length bytes, throwing
    /// <see cref="InvalidDataException"/> on any inconsistency.
    /// </summary>
    protected abstract void DecodeBlock(ReadOnlySpan<byte> src, Span<byte> dst);

    /// <inheritdoc />
    public int GetMaxCompressedLength(int sourceLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourceLength);
        var blocks = (sourceLength + MaxBlockSize - 1) / MaxBlockSize;
        return checked(sourceLength + (5 * blocks) + 1);
    }

    /// <inheritdoc />
    public void Compress(Stream input, Stream output, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var raw = ArrayPool<byte>.Shared.Rent(MaxBlockSize);
        var coded = ArrayPool<byte>.Shared.Rent(MaxBlockSize + 16);
        try
        {
            Span<byte> header = stackalloc byte[9];
            int n;
            while ((n = input.ReadAtLeast(raw.AsSpan(0, MaxBlockSize), MaxBlockSize, throwOnEndOfStream: false)) > 0)
            {
                var len = WriteBlock(raw.AsSpan(0, n), coded, header, options, out var payloadIsRaw);
                output.Write(header[..(payloadIsRaw ? 5 : 9)]);
                output.Write(payloadIsRaw ? raw.AsSpan(0, n) : coded.AsSpan(0, len));
                if (n < MaxBlockSize)
                    break;
            }

            output.WriteByte(KindEnd);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
            ArrayPool<byte>.Shared.Return(coded);
        }
    }

    /// <inheritdoc />
    public void Decompress(Stream input, Stream output, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        if (2L * MaxBlockSize > limits.MaxMemoryBytes)
            throw DecodeErrors.LimitExceeded($"{Name} needs {2L * MaxBlockSize} bytes of memory; limit is {limits.MaxMemoryBytes}.");

        var raw = ArrayPool<byte>.Shared.Rent(MaxBlockSize);
        var payload = ArrayPool<byte>.Shared.Rent(MaxBlockSize);
        try
        {
            long total = 0;
            Span<byte> header = stackalloc byte[9];
            while (true)
            {
                ReadExactly(input, header[..1]);
                if (header[0] == KindEnd)
                    return;
                if (header[0] is not (KindStored or KindCoded))
                    throw DecodeErrors.Corrupt($"Unknown block kind {header[0]}.");

                ReadExactly(input, header[1..5]);
                var rawLen = BinaryPrimitives.ReadUInt32LittleEndian(header[1..]);
                if (rawLen == 0 || rawLen > (uint)MaxBlockSize)
                    throw DecodeErrors.Corrupt($"Invalid block size {rawLen}.");
                total += rawLen;
                if (total > limits.MaxOutputBytes)
                    throw DecodeErrors.LimitExceeded($"Output exceeds MaxOutputBytes ({limits.MaxOutputBytes}).");

                var dst = raw.AsSpan(0, (int)rawLen);
                if (header[0] == KindStored)
                {
                    ReadExactly(input, dst);
                }
                else
                {
                    ReadExactly(input, header[5..9]);
                    var payloadLen = BinaryPrimitives.ReadUInt32LittleEndian(header[5..]);
                    if (payloadLen == 0 || payloadLen >= rawLen)
                        throw DecodeErrors.Corrupt($"Invalid payload size {payloadLen}.");
                    var src = payload.AsSpan(0, (int)payloadLen);
                    ReadExactly(input, src);
                    DecodeBlock(src, dst);
                }

                output.Write(dst);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    /// <inheritdoc />
    public int CompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (destination.Length < GetMaxCompressedLength(source.Length))
            throw new ArgumentException("Destination is smaller than GetMaxCompressedLength.", nameof(destination));

        var coded = ArrayPool<byte>.Shared.Rent(MaxBlockSize + 16);
        try
        {
            var written = 0;
            Span<byte> header = stackalloc byte[9];
            while (!source.IsEmpty)
            {
                var chunk = source[..Math.Min(source.Length, MaxBlockSize)];
                var len = WriteBlock(chunk, coded, header, options, out var payloadIsRaw);
                var h = header[..(payloadIsRaw ? 5 : 9)];
                h.CopyTo(destination[written..]);
                written += h.Length;
                (payloadIsRaw ? chunk : coded.AsSpan(0, len)).CopyTo(destination[written..]);
                written += payloadIsRaw ? chunk.Length : len;
                source = source[chunk.Length..];
            }

            destination[written++] = KindEnd;
            return written;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(coded);
        }
    }

    /// <inheritdoc />
    public int DecompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        var written = 0;
        while (true)
        {
            if (source.IsEmpty)
                throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
            var kind = source[0];
            if (kind == KindEnd)
                return written;
            if (kind is not (KindStored or KindCoded) || source.Length < 5)
                throw DecodeErrors.Corrupt("Invalid block header.");
            var rawLen = BinaryPrimitives.ReadUInt32LittleEndian(source[1..]);
            if (rawLen == 0 || rawLen > (uint)MaxBlockSize)
                throw DecodeErrors.Corrupt($"Invalid block size {rawLen}.");
            if (written + (long)rawLen > limits.MaxOutputBytes)
                throw DecodeErrors.LimitExceeded($"Output exceeds MaxOutputBytes ({limits.MaxOutputBytes}).");
            if (rawLen > (uint)(destination.Length - written))
                throw DecodeErrors.Corrupt("Decoded data is larger than the destination.");
            var dst = destination.Slice(written, (int)rawLen);

            if (kind == KindStored)
            {
                if (source.Length - 5 < rawLen)
                    throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
                source.Slice(5, (int)rawLen).CopyTo(dst);
                source = source[(5 + (int)rawLen)..];
            }
            else
            {
                if (source.Length < 9)
                    throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
                var payloadLen = BinaryPrimitives.ReadUInt32LittleEndian(source[5..]);
                if (payloadLen == 0 || payloadLen >= rawLen || source.Length - 9 < payloadLen)
                    throw DecodeErrors.Corrupt($"Invalid payload size {payloadLen}.");
                DecodeBlock(source.Slice(9, (int)payloadLen), dst);
                source = source[(9 + (int)payloadLen)..];
            }

            written += (int)rawLen;
        }
    }

    /// <summary>Fills <paramref name="header"/> and returns the coded length (or the raw length when stored).</summary>
    private int WriteBlock(ReadOnlySpan<byte> raw, byte[] coded, Span<byte> header, CompressionOptions options, out bool payloadIsRaw)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(header[1..], (uint)raw.Length);

        // Coded output must be strictly smaller than the raw block, so give the encoder rawLen − 1 bytes.
        var len = raw.Length > 1 ? EncodeBlock(raw, coded.AsSpan(0, raw.Length - 1), options) : -1;
        if (len <= 0)
        {
            header[0] = KindStored;
            payloadIsRaw = true;
            return raw.Length;
        }

        header[0] = KindCoded;
        BinaryPrimitives.WriteUInt32LittleEndian(header[5..], (uint)len);
        payloadIsRaw = false;
        return len;
    }

    private static void ReadExactly(Stream input, Span<byte> buffer)
    {
        if (input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) != buffer.Length)
            throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
    }
}
