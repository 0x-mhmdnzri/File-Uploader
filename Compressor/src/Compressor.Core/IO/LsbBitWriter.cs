using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Compressor.IO;

/// <summary>
/// Writes bit fields least-significant-bit first, the order DEFLATE (RFC 1951 §3.1.1) uses: the first
/// bit written lands in bit 0 of the first byte.
/// </summary>
/// <remarks>
/// Bits accumulate in a 64-bit register and leave it 32 at a time, so the per-call cost is a shift,
/// an OR and (one call in ~4) a 4-byte store, with no per-bit or per-byte stream call. Output goes to a
/// pooled byte buffer that is either flushed to a <see cref="Stream"/> when full, or kept in memory
/// for the span API (<see cref="WrittenSpan"/>).
/// </remarks>
internal sealed class LsbBitWriter : IDisposable
{
    private const int FlushThreshold = 64 * 1024;

    private readonly Stream? _sink;
    private byte[] _buf;
    private int _pos;
    private ulong _bits;
    private int _count;

    /// <summary>Creates a writer. With a <paramref name="sink"/> the buffer is flushed whenever it fills.</summary>
    public LsbBitWriter(Stream? sink, int initialCapacity = FlushThreshold)
    {
        _sink = sink;
        _buf = ArrayPool<byte>.Shared.Rent(Math.Max(initialCapacity, 64));
    }

    /// <summary>Bytes already handed to the sink.</summary>
    public long BytesFlushed { get; private set; }

    /// <summary>Total bits written so far (flushed, buffered and pending).</summary>
    public long BitPosition => ((BytesFlushed + _pos) << 3) + _count;

    /// <summary>The bytes written so far when there is no sink. Valid after <see cref="Finish"/>.</summary>
    public ReadOnlySpan<byte> WrittenSpan => _buf.AsSpan(0, _pos);

    /// <summary>Writes the low <paramref name="n"/> bits of <paramref name="value"/> (0 ≤ n ≤ 32).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBits(uint value, int n)
    {
        Debug.Assert(n is >= 0 and <= 32);
        Debug.Assert(n == 32 || value >> n == 0, "value has bits above n");

        // _count ≤ 31 before the add and n ≤ 32, so at most 63 bits are live: never overflows.
        _bits |= (ulong)value << _count;
        _count += n;
        if (_count >= 32)
        {
            if (_buf.Length - _pos < 4)
                MakeRoom(4);
            BinaryPrimitives.WriteUInt32LittleEndian(_buf.AsSpan(_pos), (uint)_bits);
            _pos += 4;
            _bits >>= 32;
            _count -= 32;
        }
    }

    /// <summary>Pads with zero bits up to the next byte boundary and moves whole bytes to the buffer.</summary>
    public void AlignToByte()
    {
        var pad = (8 - (_count & 7)) & 7;
        if (pad != 0)
            WriteBits(0, pad);
        while (_count >= 8)
        {
            if (_pos == _buf.Length)
                MakeRoom(1);
            _buf[_pos++] = (byte)_bits;
            _bits >>= 8;
            _count -= 8;
        }
    }

    /// <summary>Writes raw bytes. The writer must be byte-aligned (call <see cref="AlignToByte"/> first).</summary>
    public void WriteAlignedBytes(ReadOnlySpan<byte> data)
    {
        if (_count != 0)
            throw new InvalidOperationException("Writer is not byte-aligned.");
        while (!data.IsEmpty)
        {
            if (_pos == _buf.Length)
                MakeRoom(Math.Min(data.Length, FlushThreshold));
            var n = Math.Min(data.Length, _buf.Length - _pos);
            data[..n].CopyTo(_buf.AsSpan(_pos));
            _pos += n;
            data = data[n..];
        }
    }

    /// <summary>Pads the last byte with zeros and flushes everything to the sink (if any).</summary>
    public void Finish()
    {
        AlignToByte();
        if (_sink is not null)
            FlushToSink();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        var buf = _buf;
        _buf = [];
        if (buf.Length > 0)
            ArrayPool<byte>.Shared.Return(buf);
    }

    private void MakeRoom(int needed)
    {
        if (_sink is not null && _pos >= Math.Min(FlushThreshold, _buf.Length - needed + 1))
        {
            FlushToSink();
            if (_buf.Length - _pos >= needed)
                return;
        }

        var bigger = ArrayPool<byte>.Shared.Rent(Math.Max(_buf.Length * 2, _pos + needed));
        _buf.AsSpan(0, _pos).CopyTo(bigger);
        ArrayPool<byte>.Shared.Return(_buf);
        _buf = bigger;
    }

    private void FlushToSink()
    {
        if (_pos == 0)
            return;
        _sink!.Write(_buf, 0, _pos);
        BytesFlushed += _pos;
        _pos = 0;
    }
}
