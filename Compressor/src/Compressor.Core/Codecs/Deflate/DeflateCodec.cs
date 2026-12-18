using System.Buffers;
using Compressor.Abstractions;
using Compressor.IO;

namespace Compressor.Codecs.Deflate;

/// <summary>
/// Raw DEFLATE (RFC 1951), interoperable with <c>System.IO.Compression.DeflateStream</c>, zlib and
/// every other conforming implementation in both directions.
/// </summary>
public sealed class DeflateCodec : IBlockCodec
{
    private const int ReadBufferSize = 64 * 1024;

    /// <summary>Shared instance; the codec is stateless.</summary>
    public static DeflateCodec Instance { get; } = new();

    /// <inheritdoc />
    public CodecId Id => CodecId.Deflate;

    /// <inheritdoc />
    public string Name => "deflate";

    /// <summary>Decoder memory: window buffer plus three decode tables, rounded up.</summary>
    internal const long DecoderMemoryBytes = 512 * 1024;

    /// <inheritdoc />
    public void Compress(Stream input, Stream output, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        using var deflater = new Deflater(output, options.Level);
        CompressStream(input, deflater, observe: null);
        deflater.Finish();
    }

    /// <inheritdoc />
    public void Decompress(Stream input, Stream output, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        CheckMemory(limits);
        var buffer = ArrayPool<byte>.Shared.Rent(ReadBufferSize);
        try
        {
            new Inflater(new LsbBitReader(input, buffer), output, limits.MaxOutputBytes).Run();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc />
    /// <remarks>Each block costs at most its stored size: 5 header bytes per 65535 input bytes, plus 1 byte of padding.</remarks>
    public int GetMaxCompressedLength(int sourceLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourceLength);
        var blocks = Math.Max(1, (sourceLength + Deflater.ChunkSize - 1) / Deflater.ChunkSize);
        return checked(sourceLength + (5 * blocks) + 8);
    }

    /// <inheritdoc />
    public int CompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (destination.Length < GetMaxCompressedLength(source.Length))
            throw new ArgumentException("Destination is smaller than GetMaxCompressedLength.", nameof(destination));

        using var deflater = new Deflater(null, options.Level);
        do
        {
            var chunk = source[..Math.Min(source.Length, Deflater.ChunkSize)];
            source = source[chunk.Length..];
            deflater.Write(chunk, final: source.IsEmpty);
        }
        while (!source.IsEmpty);

        deflater.Finish();
        deflater.Output.CopyTo(destination);
        return deflater.Output.Length;
    }

    /// <inheritdoc />
    public int DecompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        CheckMemory(limits);
        var src = ArrayPool<byte>.Shared.Rent(source.Length);
        var dst = ArrayPool<byte>.Shared.Rent(destination.Length);
        try
        {
            source.CopyTo(src);
            var produced = DecompressArray(src, 0, source.Length, dst, destination.Length, limits.MaxOutputBytes);
            dst.AsSpan(0, produced).CopyTo(destination);
            return produced;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(src);
            ArrayPool<byte>.Shared.Return(dst);
        }
    }

    /// <summary>Array-based decode used by the container (avoids the copies the span API needs).</summary>
    internal static int DecompressArray(byte[] src, int offset, int count, byte[] dst, int dstCapacity, long maxOutput)
    {
        var inflater = new Inflater(new LsbBitReader(src, offset, count), dst, dstCapacity, maxOutput);
        inflater.Run();
        return (int)inflater.TotalOutput;
    }

    /// <summary>Feeds a stream through a deflater chunk by chunk, with one chunk of look-ahead to place the final bit.</summary>
    internal static void CompressStream(Stream input, Deflater deflater, ChunkObserver? observe)
    {
        var a = ArrayPool<byte>.Shared.Rent(Deflater.ChunkSize);
        var b = ArrayPool<byte>.Shared.Rent(Deflater.ChunkSize);
        try
        {
            var cur = input.ReadAtLeast(a.AsSpan(0, Deflater.ChunkSize), Deflater.ChunkSize, throwOnEndOfStream: false);
            while (true)
            {
                var next = cur == Deflater.ChunkSize
                    ? input.ReadAtLeast(b.AsSpan(0, Deflater.ChunkSize), Deflater.ChunkSize, throwOnEndOfStream: false)
                    : 0;
                observe?.Invoke(a.AsSpan(0, cur));
                deflater.Write(a.AsSpan(0, cur), final: next == 0);
                if (next == 0)
                    return;
                (a, b) = (b, a);
                cur = next;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(a);
            ArrayPool<byte>.Shared.Return(b);
        }
    }

    private static void CheckMemory(DecompressionLimits limits)
    {
        if (DecoderMemoryBytes > limits.MaxMemoryBytes)
            throw DecodeErrors.LimitExceeded($"DEFLATE needs {DecoderMemoryBytes} bytes of memory; limit is {limits.MaxMemoryBytes}.");
    }
}

/// <summary>Sees each input chunk before it is compressed (used for gzip/zlib checksums).</summary>
internal delegate void ChunkObserver(ReadOnlySpan<byte> chunk);
