using System.Buffers;
using Compressor.Abstractions;

namespace Compressor.Codecs;

/// <summary>
/// Copies bytes unchanged. It compresses nothing, which is exactly why it exists: by the pigeonhole
/// principle no lossless codec can shrink every input, and already-compressed data (JPEG, MP4, ZIP)
/// usually grows under any real codec. The container falls back to this codec for such blocks, so the
/// worst case costs only the container's framing overhead.
/// </summary>
/// <remarks>Raw format: the payload is the original bytes, with no header (the container frames it).</remarks>
public sealed class StoredCodec : IBlockCodec
{
    private const int BufferSize = 64 * 1024;

    /// <summary>Shared instance; the codec is stateless.</summary>
    public static StoredCodec Instance { get; } = new();

    /// <inheritdoc />
    public CodecId Id => CodecId.Stored;

    /// <inheritdoc />
    public string Name => "stored";

    /// <inheritdoc />
    public void Compress(Stream input, Stream output, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        Copy(input, output, long.MaxValue);
    }

    /// <inheritdoc />
    public void Decompress(Stream input, Stream output, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        Copy(input, output, limits.MaxOutputBytes);
    }

    /// <inheritdoc />
    public int GetMaxCompressedLength(int sourceLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourceLength);
        return sourceLength;
    }

    /// <inheritdoc />
    public int CompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (destination.Length < source.Length)
            throw new ArgumentException("Destination is smaller than GetMaxCompressedLength.", nameof(destination));
        source.CopyTo(destination);
        return source.Length;
    }

    /// <inheritdoc />
    public int DecompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        if (source.Length > limits.MaxOutputBytes)
            throw DecodeErrors.LimitExceeded($"Output exceeds MaxOutputBytes ({limits.MaxOutputBytes}).");
        if (source.Length > destination.Length)
            throw DecodeErrors.Corrupt("Stored block is larger than its declared size.");
        source.CopyTo(destination);
        return source.Length;
    }

    private static void Copy(Stream input, Stream output, long maxBytes)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long total = 0;
            int read;
            while ((read = input.Read(buffer, 0, BufferSize)) > 0)
            {
                total += read;
                if (total > maxBytes)
                    throw DecodeErrors.LimitExceeded($"Output exceeds MaxOutputBytes ({maxBytes}).");
                output.Write(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
