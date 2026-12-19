namespace Compressor.Abstractions;

/// <summary>
/// A lossless, streaming codec. Implementations use bounded memory regardless of input size and
/// never read the whole input into memory.
/// </summary>
/// <remarks>
/// The interface is called once per stream, not per byte, so its virtual dispatch costs nothing
/// measurable; the coding loops inside each codec are sealed, non-virtual code. Implementations are
/// stateless and thread-safe: all per-stream state lives in locals or in objects created per call.
/// </remarks>
public interface ICodec
{
    /// <summary>The identifier written to container headers.</summary>
    CodecId Id { get; }

    /// <summary>Human-readable name, e.g. "deflate".</summary>
    string Name { get; }

    /// <summary>Reads <paramref name="input"/> to its end and writes the compressed form to <paramref name="output"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The options are invalid or the memory budget is too small.</exception>
    void Compress(Stream input, Stream output, CompressionOptions options);

    /// <summary>Reads one compressed stream from <paramref name="input"/> and writes the original bytes to <paramref name="output"/>.</summary>
    /// <exception cref="InvalidDataException">
    /// The input is malformed or would exceed <paramref name="limits"/>; <see cref="DecodeErrors.GetFailure"/>
    /// tells which.
    /// </exception>
    void Decompress(Stream input, Stream output, DecompressionLimits limits);
}

/// <summary>
/// Optional span-based fast path for small in-memory blocks (no stream overhead, no allocation).
/// The container uses it for its independent blocks.
/// </summary>
public interface IBlockCodec : ICodec
{
    /// <summary>
    /// Worst-case compressed size of <paramref name="sourceLength"/> bytes. A destination of this size
    /// always suffices for <see cref="CompressBlock"/>.
    /// </summary>
    int GetMaxCompressedLength(int sourceLength);

    /// <summary>Compresses <paramref name="source"/> into <paramref name="destination"/> and returns the bytes written.</summary>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is smaller than <see cref="GetMaxCompressedLength"/>.</exception>
    int CompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, CompressionOptions options);

    /// <summary>
    /// Decompresses <paramref name="source"/> into <paramref name="destination"/> and returns the bytes
    /// written. Output larger than <paramref name="destination"/> is treated as corrupt input.
    /// </summary>
    /// <exception cref="InvalidDataException">The input is malformed or exceeds the limits.</exception>
    int DecompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, DecompressionLimits limits);
}
