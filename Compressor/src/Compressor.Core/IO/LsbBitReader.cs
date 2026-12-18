using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Compressor.Abstractions;

namespace Compressor.IO;

/// <summary>
/// Reads bit fields least-significant-bit first (DEFLATE order) from a stream or an in-memory array.
/// </summary>
/// <remarks>
/// <para>
/// A 64-bit register is refilled 7–8 bytes at a time, so <see cref="PeekBits"/> can look ahead up to
/// 32 bits without touching the stream. Past the end of the input, peeks see zero bits: that lets a
/// table-driven Huffman decoder peek its full table width even when the last code is shorter.
/// </para>
/// <para>
/// Truncation is detected in <see cref="Consume"/>: consuming a bit that was never read from the input
/// throws <see cref="InvalidDataException"/>. So a truncated stream can never be silently decoded
/// as if it ended in zeros.
/// </para>
/// </remarks>
internal sealed class LsbBitReader
{
    private readonly Stream? _source;
    private readonly byte[] _buf;
    private int _pos;
    private int _end;
    private bool _sourceDone;
    private ulong _bits;
    private int _count; // real (not padding) bits in _bits

    /// <summary>Reads from <paramref name="source"/> using <paramref name="buffer"/> as the read buffer.</summary>
    public LsbBitReader(Stream source, byte[] buffer)
    {
        _source = source;
        _buf = buffer;
    }

    /// <summary>Reads <paramref name="count"/> bytes of <paramref name="data"/> starting at <paramref name="offset"/>.</summary>
    public LsbBitReader(byte[] data, int offset, int count)
    {
        _buf = data;
        _pos = offset;
        _end = offset + count;
        _sourceDone = true;
    }

    /// <summary>Total bytes pulled from the source/array so far (including bits still buffered).</summary>
    public long BytesFetched { get; private set; }

    /// <summary>Returns the next <paramref name="n"/> bits (0 ≤ n ≤ 32) without consuming them. Zero-padded at end of input.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint PeekBits(int n)
    {
        if (_count < n)
            Refill();
        return (uint)(_bits & ((1UL << n) - 1));
    }

    /// <summary>Consumes <paramref name="n"/> bits previously peeked.</summary>
    /// <exception cref="InvalidDataException">The input ended before these bits.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Consume(int n)
    {
        if (n > _count)
        {
            Refill();
            if (n > _count)
                throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
        }

        _bits >>= n;
        _count -= n;
    }

    /// <summary>Reads and consumes <paramref name="n"/> bits (0 ≤ n ≤ 32).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadBits(int n)
    {
        var v = PeekBits(n);
        Consume(n);
        return v;
    }

    /// <summary>Discards bits up to the next byte boundary.</summary>
    public void AlignToByte() => Consume(_count & 7);

    /// <summary>Reads exactly <paramref name="destination"/>.Length bytes. The reader must be byte-aligned.</summary>
    /// <exception cref="InvalidDataException">The input ended first.</exception>
    public void ReadAlignedBytes(Span<byte> destination)
    {
        if ((_count & 7) != 0)
            throw new InvalidOperationException("Reader is not byte-aligned.");

        // Whole bytes still in the register come first.
        while (_count > 0 && !destination.IsEmpty)
        {
            destination[0] = (byte)_bits;
            destination = destination[1..];
            _bits >>= 8;
            _count -= 8;
        }

        while (!destination.IsEmpty)
        {
            if (_pos == _end && !FillBuffer())
                throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
            var n = Math.Min(destination.Length, _end - _pos);
            _buf.AsSpan(_pos, n).CopyTo(destination);
            _pos += n;
            destination = destination[n..];
        }
    }

    /// <summary>
    /// True when the reader is byte-aligned and no input remains at all (used to detect the end of a
    /// multi-member gzip stream).
    /// </summary>
    public bool IsAtEnd()
    {
        if (_count >= 8)
            return false;
        return _pos == _end && !FillBuffer();
    }

    private void Refill()
    {
        if (_end - _pos >= 8)
        {
            // Fast path: one unaligned 8-byte load supplies (63 - _count) / 8 whole bytes.
            var take = (63 - _count) >> 3;
            var word = BinaryPrimitives.ReadUInt64LittleEndian(_buf.AsSpan(_pos));
            _bits |= (word & ((1UL << (take << 3)) - 1)) << _count;
            _count += take << 3;
            _pos += take;
            return;
        }

        while (_count <= 56)
        {
            if (_pos == _end && !FillBuffer())
                return;
            _bits |= (ulong)_buf[_pos++] << _count;
            _count += 8;
        }
    }

    private bool FillBuffer()
    {
        if (_sourceDone)
            return false;
        var n = _source!.Read(_buf, 0, _buf.Length);
        if (n <= 0)
        {
            _sourceDone = true;
            return false;
        }

        _pos = 0;
        _end = n;
        BytesFetched += n;
        return true;
    }
}
