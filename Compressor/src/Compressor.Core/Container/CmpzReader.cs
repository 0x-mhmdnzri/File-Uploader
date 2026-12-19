using System.Buffers;
using System.Buffers.Binary;
using Compressor.Abstractions;
using Compressor.Codecs;
using Compressor.Codecs.Deflate;
using Compressor.IO;

namespace Compressor.Container;

/// <summary>Reads <c>.cmpz</c> containers front to back (input need not be seekable).</summary>
public static class CmpzReader
{
    /// <summary>
    /// Decompresses a whole container, verifying every block checksum before writing that block, then the
    /// index and footer. Returns the number of bytes written.
    /// </summary>
    public static long Decompress(Stream input, Stream output, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();

        Span<byte> h = stackalloc byte[CmpzFormat.HeaderSize];
        ReadExactly(input, h);
        var blockSize = CmpzFormat.ReadHeader(h, limits);

        var raw = ArrayPool<byte>.Shared.Rent(blockSize);
        var payload = ArrayPool<byte>.Shared.Rent(MaxPayload(blockSize));
        try
        {
            var offsets = new List<long>();
            long position = CmpzFormat.HeaderSize, total = 0;
            var sawPartial = false;
            while (true)
            {
                ReadExactly(input, h[..1]);
                if (h[0] == CmpzFormat.EndOfBlocks)
                    break;
                if (sawPartial)
                    throw DecodeErrors.Corrupt("Only the last block may be shorter than the block size.");
                ReadExactly(input, h[1..CmpzFormat.BlockHeaderSize]);
                var bh = CmpzFormat.ReadBlockHeader(h, blockSize);
                sawPartial = bh.RawLength < blockSize;
                total += bh.RawLength;
                if (total > limits.MaxOutputBytes)
                    throw DecodeErrors.LimitExceeded($"Output exceeds MaxOutputBytes ({limits.MaxOutputBytes}).");

                ReadExactly(input, payload.AsSpan(0, bh.StoredLength));
                DecodeBlock(bh, payload, raw, limits);
                output.Write(raw, 0, bh.RawLength);
                offsets.Add(position);
                position += CmpzFormat.BlockHeaderSize + bh.StoredLength;
            }

            position++;
            var index = new byte[8 * offsets.Count];
            ReadExactly(input, index);
            Span<byte> f = stackalloc byte[CmpzFormat.FooterSize];
            ReadExactly(input, f);
            var footer = CmpzFormat.ReadFooter(f);
            if (footer.IndexOffset != position || footer.OriginalLength != total || footer.BlockCount != offsets.Count)
                throw DecodeErrors.Corrupt("Container footer does not match its blocks.");
            if (footer.Crc != Crc32C.Update(Crc32C.Update(0, index), f[..20]))
                throw DecodeErrors.Corrupt("Container index checksum mismatch.");
            for (var i = 0; i < offsets.Count; i++)
            {
                if (BinaryPrimitives.ReadInt64LittleEndian(index.AsSpan(8 * i)) != offsets[i])
                    throw DecodeErrors.Corrupt("Container index does not match its blocks.");
            }

            if (input.ReadByte() >= 0)
                throw DecodeErrors.Corrupt("Unexpected data after the container footer.");
            return total;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(raw);
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    /// <summary>Largest payload any block of <paramref name="blockSize"/> raw bytes may have.</summary>
    internal static int MaxPayload(int blockSize)
    {
        var max = blockSize;
        foreach (var c in CodecRegistry.All)
        {
            if (c is IBlockCodec b)
                max = Math.Max(max, b.GetMaxCompressedLength(blockSize));
        }

        return max;
    }

    /// <summary>Decodes one block payload into <paramref name="raw"/> and verifies its CRC-32C.</summary>
    internal static void DecodeBlock(CmpzFormat.BlockHeader bh, byte[] payload, byte[] raw, DecompressionLimits limits)
    {
        int produced;
        if (bh.Codec.Id == CodecId.Stored)
        {
            if (bh.StoredLength != bh.RawLength)
                throw DecodeErrors.Corrupt("Stored block size mismatch.");
            Buffer.BlockCopy(payload, 0, raw, 0, bh.RawLength);
            produced = bh.RawLength;
        }
        else if (bh.Codec.Id == CodecId.Deflate)
        {
            produced = DeflateCodec.DecompressArray(payload, 0, bh.StoredLength, raw, bh.RawLength, bh.RawLength);
        }
        else
        {
            produced = bh.Codec.DecompressBlock(payload.AsSpan(0, bh.StoredLength), raw.AsSpan(0, bh.RawLength),
                limits with { MaxOutputBytes = bh.RawLength });
        }

        if (produced != bh.RawLength)
            throw DecodeErrors.Corrupt("Block decoded to the wrong size.");
        if (Crc32C.Update(0, raw.AsSpan(0, bh.RawLength)) != bh.Crc)
            throw DecodeErrors.Corrupt("Block checksum mismatch.");
    }

    private static void ReadExactly(Stream input, Span<byte> buffer)
    {
        if (input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) != buffer.Length)
            throw DecodeErrors.Corrupt("Unexpected end of container.");
    }
}

/// <summary>
/// A read-only, seekable view of the original bytes of a container on a seekable stream. Only the
/// blocks a read touches are decoded (one block is cached), so HTTP Range requests on a large file
/// cost one or two block decodes, not a full decompression.
/// </summary>
public sealed class CmpzReadStream : Stream
{
    private readonly Stream _inner;
    private readonly bool _leaveOpen;
    private readonly DecompressionLimits _limits;
    private readonly int _blockSize;
    private readonly long _length;
    private readonly long[] _offsets;
    private readonly long _blocksEnd; // position of the end-of-blocks marker
    private byte[]? _raw;
    private byte[]? _payload;
    private int _cachedBlock = -1;
    private long _position;

    private CmpzReadStream(Stream inner, bool leaveOpen, DecompressionLimits limits, int blockSize, long length, long[] offsets, long blocksEnd)
    {
        _inner = inner;
        _leaveOpen = leaveOpen;
        _limits = limits;
        _blockSize = blockSize;
        _length = length;
        _offsets = offsets;
        _blocksEnd = blocksEnd;
    }

    /// <summary>
    /// Opens a container for random access, validating its header, footer and index up front.
    /// </summary>
    /// <exception cref="InvalidDataException">The container is malformed or exceeds <paramref name="limits"/>.</exception>
    public static CmpzReadStream Open(Stream seekable, DecompressionLimits limits, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(seekable);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        if (!seekable.CanSeek || !seekable.CanRead)
            throw new ArgumentException("Random access needs a readable, seekable stream.", nameof(seekable));

        var fileLength = seekable.Length;
        if (fileLength < CmpzFormat.HeaderSize + 1 + CmpzFormat.FooterSize)
            throw DecodeErrors.Corrupt("Container is too short.");

        Span<byte> h = stackalloc byte[CmpzFormat.HeaderSize];
        ReadAt(seekable, 0, h);
        var blockSize = CmpzFormat.ReadHeader(h, limits);

        Span<byte> f = stackalloc byte[CmpzFormat.FooterSize];
        ReadAt(seekable, fileLength - CmpzFormat.FooterSize, f);
        var footer = CmpzFormat.ReadFooter(f);
        CmpzFormat.ValidateFooter(footer, blockSize, limits);
        if (footer.IndexOffset + (8L * footer.BlockCount) + CmpzFormat.FooterSize != fileLength)
            throw DecodeErrors.Corrupt("Container index position is inconsistent.");

        var index = new byte[8 * footer.BlockCount];
        ReadAt(seekable, footer.IndexOffset, index);
        if (footer.Crc != Crc32C.Update(Crc32C.Update(0, index), f[..20]))
            throw DecodeErrors.Corrupt("Container index checksum mismatch.");

        var blocksEnd = footer.IndexOffset - 1;
        Span<byte> marker = stackalloc byte[1];
        ReadAt(seekable, blocksEnd, marker);
        if (marker[0] != CmpzFormat.EndOfBlocks)
            throw DecodeErrors.Corrupt("Container end-of-blocks marker is missing.");

        var offsets = new long[footer.BlockCount];
        long expect = CmpzFormat.HeaderSize;
        for (var i = 0; i < offsets.Length; i++)
        {
            offsets[i] = BinaryPrimitives.ReadInt64LittleEndian(index.AsSpan(8 * i));
            if ((i == 0 && offsets[i] != expect) || offsets[i] < expect || offsets[i] + CmpzFormat.BlockHeaderSize > blocksEnd)
                throw DecodeErrors.Corrupt("Container index offsets are invalid.");
            expect = offsets[i] + CmpzFormat.BlockHeaderSize;
        }

        if (offsets.Length == 0 && blocksEnd != CmpzFormat.HeaderSize)
            throw DecodeErrors.Corrupt("Container index offsets are invalid.");

        return new CmpzReadStream(seekable, leaveOpen, limits, blockSize, footer.OriginalLength, offsets, blocksEnd);
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => true;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <summary>Length of the original (uncompressed) data.</summary>
    public override long Length => _length;

    /// <inheritdoc />
    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        if (_position >= _length || buffer.IsEmpty)
            return 0;
        var block = (int)(_position / _blockSize);
        if (block != _cachedBlock)
        {
            var (start, stored) = PrepareBlock(block);
            _inner.Seek(start, SeekOrigin.Begin);
            ReadInner(_payload.AsSpan(0, CmpzFormat.BlockHeaderSize + stored));
            FinishBlock(block);
        }

        return CopyOut(buffer, block);
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_position >= _length || buffer.IsEmpty)
            return 0;
        var block = (int)(_position / _blockSize);
        if (block != _cachedBlock)
        {
            var (start, stored) = PrepareBlock(block);
            _inner.Seek(start, SeekOrigin.Begin);
            var want = CmpzFormat.BlockHeaderSize + stored;
            if (await _inner.ReadAtLeastAsync(_payload.AsMemory(0, want), want, throwOnEndOfStream: false, cancellationToken)
                    .ConfigureAwait(false) != want)
                throw DecodeErrors.Corrupt("Unexpected end of container.");
            FinishBlock(block);
        }

        return CopyOut(buffer.Span, block);
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        return _position;
    }

    /// <inheritdoc />
    public override void Flush() { }

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_raw is not null)
                ArrayPool<byte>.Shared.Return(_raw);
            if (_payload is not null)
                ArrayPool<byte>.Shared.Return(_payload);
            _raw = _payload = null;
            if (!_leaveOpen)
                _inner.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Returns the file offset of block <paramref name="block"/> and its exact stored size (from the index).</summary>
    private (long Start, int Stored) PrepareBlock(int block)
    {
        _raw ??= ArrayPool<byte>.Shared.Rent(_blockSize);
        _payload ??= ArrayPool<byte>.Shared.Rent(CmpzFormat.BlockHeaderSize + CmpzReader.MaxPayload(_blockSize));
        _cachedBlock = -1;
        var start = _offsets[block];
        var next = block + 1 < _offsets.Length ? _offsets[block + 1] : _blocksEnd;
        var stored = next - start - CmpzFormat.BlockHeaderSize;
        if (stored < 0 || stored > _payload.Length - CmpzFormat.BlockHeaderSize)
            throw DecodeErrors.Corrupt("Container block size is inconsistent with its index.");
        return (start, (int)stored);
    }

    private void FinishBlock(int block)
    {
        var bh = CmpzFormat.ReadBlockHeader(_payload.AsSpan(0, CmpzFormat.BlockHeaderSize), _blockSize);
        var expectedRaw = (int)Math.Min(_blockSize, _length - ((long)block * _blockSize));
        var next = block + 1 < _offsets.Length ? _offsets[block + 1] : _blocksEnd;
        if (bh.RawLength != expectedRaw || bh.StoredLength != next - _offsets[block] - CmpzFormat.BlockHeaderSize)
            throw DecodeErrors.Corrupt("Container block header does not match the index.");

        // Shift the payload to the start of the buffer so codecs see it at offset 0.
        Buffer.BlockCopy(_payload!, CmpzFormat.BlockHeaderSize, _payload!, 0, bh.StoredLength);
        CmpzReader.DecodeBlock(bh, _payload!, _raw!, _limits);
        _cachedBlock = block;
    }

    private int CopyOut(Span<byte> buffer, int block)
    {
        var within = (int)(_position - ((long)block * _blockSize));
        var available = (int)Math.Min(_blockSize, _length - ((long)block * _blockSize)) - within;
        var n = Math.Min(available, buffer.Length);
        _raw.AsSpan(within, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    private void ReadInner(Span<byte> buffer)
    {
        if (_inner.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) != buffer.Length)
            throw DecodeErrors.Corrupt("Unexpected end of container.");
    }

    private static void ReadAt(Stream s, long offset, Span<byte> buffer)
    {
        s.Seek(offset, SeekOrigin.Begin);
        if (s.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) != buffer.Length)
            throw DecodeErrors.Corrupt("Unexpected end of container.");
    }
}
