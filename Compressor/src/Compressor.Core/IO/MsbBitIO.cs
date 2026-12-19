using System.Diagnostics;
using Compressor.Abstractions;

namespace Compressor.IO;

/// <summary>
/// Writes bit fields most-significant-bit first: the first bit written is bit 7 of the first byte.
/// This is the natural order for arithmetic/range-coded and canonical-Huffman formats that compare
/// codes numerically. Writes into a growable in-memory buffer.
/// </summary>
internal sealed class MsbBitWriter
{
    private byte[] _buf;
    private int _pos;
    private ulong _bits; // pending bits are the low _count bits
    private int _count;

    public MsbBitWriter(int initialCapacity = 256) => _buf = new byte[Math.Max(initialCapacity, 8)];

    /// <summary>Writes the low <paramref name="n"/> bits of <paramref name="value"/> (0 ≤ n ≤ 32), high bit first.</summary>
    public void WriteBits(uint value, int n)
    {
        Debug.Assert(n is >= 0 and <= 32);
        Debug.Assert(n == 32 || value >> n == 0);
        _bits = (_bits << n) | value; // _count ≤ 7 before the shift, so ≤ 39 live bits
        _count += n;
        while (_count >= 8)
        {
            _count -= 8;
            if (_pos == _buf.Length)
                Array.Resize(ref _buf, _buf.Length * 2);
            _buf[_pos++] = (byte)(_bits >> _count);
        }

        _bits &= (1UL << _count) - 1;
    }

    /// <summary>Pads the final byte with zero bits and returns everything written.</summary>
    public byte[] ToArray()
    {
        if (_count > 0)
            WriteBits(0, 8 - _count);
        return _buf.AsSpan(0, _pos).ToArray();
    }
}

/// <summary>Reads bit fields most-significant-bit first from an in-memory buffer.</summary>
internal sealed class MsbBitReader
{
    private readonly byte[] _data;
    private readonly int _end;
    private int _pos;
    private ulong _bits;
    private int _count;

    public MsbBitReader(byte[] data, int offset, int count)
    {
        _data = data;
        _pos = offset;
        _end = offset + count;
    }

    /// <summary>Reads <paramref name="n"/> bits (0 ≤ n ≤ 32), high bit first.</summary>
    /// <exception cref="InvalidDataException">The input ended first.</exception>
    public uint ReadBits(int n)
    {
        while (_count < n)
        {
            if (_pos == _end)
                throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
            _bits = (_bits << 8) | _data[_pos++];
            _count += 8;
        }

        _count -= n;
        var v = (uint)(_bits >> _count) & (uint)((1UL << n) - 1);
        _bits &= (1UL << _count) - 1;
        return v;
    }
}
