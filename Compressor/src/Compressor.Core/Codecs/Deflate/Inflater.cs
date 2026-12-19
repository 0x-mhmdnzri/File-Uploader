using Compressor.Abstractions;
using Compressor.Entropy;
using Compressor.IO;
using static Compressor.Codecs.Deflate.DeflateTables;

namespace Compressor.Codecs.Deflate;

/// <summary>Which running checksum the inflater keeps over its output.</summary>
internal enum OutputChecksum
{
    None,
    Crc32,
    Adler32,
}

/// <summary>
/// DEFLATE decoder (RFC 1951) for untrusted input. Every structural rule is checked: block types,
/// stored-length complements, code-length counts, over-subscribed or incomplete codes, a missing
/// end-of-block code, symbols 286/287 and 30/31, and distances reaching before the start of output.
/// Output is bounded by <see cref="DecompressionLimits.MaxOutputBytes"/>; memory is fixed
/// (a 96 KiB window plus three 128 KiB decode tables).
/// </summary>
internal sealed class Inflater
{
    private const int BufferSize = WindowSize + (64 * 1024);

    private static readonly HuffmanDecoder FixedLit = BuildFixed(FixedLitLengths);
    private static readonly HuffmanDecoder FixedDist = BuildFixed(FixedDistLengths);

    private readonly LsbBitReader _in;
    private readonly long _maxOutput;
    private readonly OutputChecksum _checksumKind;
    private readonly byte[] _win = new byte[BufferSize];
    private readonly HuffmanDecoder _lit = new();
    private readonly HuffmanDecoder _dist = new();
    private readonly HuffmanDecoder _cl = new();
    private readonly byte[] _lens = new byte[LitLenCodes + DistCodes];

    private readonly Stream? _outStream;
    private readonly byte[]? _outArray;
    private readonly int _outArrayCapacity;
    private int _outArrayPos;

    private int _pos;     // write position in _win
    private int _flushed; // _win[.._flushed) already delivered
    private long _total;  // bytes produced

    /// <summary>Decodes into a stream.</summary>
    public Inflater(LsbBitReader input, Stream output, long maxOutput, OutputChecksum checksum = OutputChecksum.None)
        : this(input, maxOutput, checksum) => _outStream = output;

    /// <summary>
    /// Decodes into the first <paramref name="capacity"/> bytes of <paramref name="output"/>; producing
    /// more is treated as corrupt input.
    /// </summary>
    public Inflater(LsbBitReader input, byte[] output, int capacity, long maxOutput)
        : this(input, maxOutput, OutputChecksum.None)
    {
        _outArray = output;
        _outArrayCapacity = capacity;
    }

    private Inflater(LsbBitReader input, long maxOutput, OutputChecksum checksum)
    {
        _in = input;
        _maxOutput = maxOutput;
        _checksumKind = checksum;
        Checksum = checksum == OutputChecksum.Adler32 ? 1u : 0u;
    }

    /// <summary>Bytes produced.</summary>
    public long TotalOutput => _total;

    /// <summary>Running CRC-32 or Adler-32 of the output (per the constructor), valid after <see cref="Run"/>.</summary>
    public uint Checksum { get; private set; }

    /// <summary>Decodes blocks until the final one and flushes the output.</summary>
    public void Run()
    {
        bool final;
        do
        {
            final = _in.ReadBits(1) == 1;
            switch (_in.ReadBits(2))
            {
                case 0: Stored(); break;
                case 1: Codes(FixedLit, FixedDist); break;
                case 2:
                    ReadDynamicTables();
                    Codes(_lit, _dist);
                    break;
                default: throw DecodeErrors.Corrupt("Invalid DEFLATE block type 3.");
            }
        }
        while (!final);

        Flush();
    }

    private void Stored()
    {
        _in.AlignToByte();
        var len = (int)_in.ReadBits(16);
        var nlen = (int)_in.ReadBits(16);
        if ((len ^ 0xFFFF) != nlen)
            throw DecodeErrors.Corrupt("Stored block length does not match its complement.");
        CountOutput(len);

        while (len > 0)
        {
            if (_pos == BufferSize)
                FlushAndSlide();
            var n = Math.Min(len, BufferSize - _pos);
            _in.ReadAlignedBytes(_win.AsSpan(_pos, n));
            _pos += n;
            len -= n;
        }
    }

    private void ReadDynamicTables()
    {
        var hlit = (int)_in.ReadBits(5) + 257;
        var hdist = (int)_in.ReadBits(5) + 1;
        var hclen = (int)_in.ReadBits(4) + 4;
        if (hlit > LitLenCodes || hdist > DistCodes)
            throw DecodeErrors.Corrupt("Too many literal/length or distance codes.");

        Span<byte> clLens = stackalloc byte[CodeLengthCodes];
        for (var i = 0; i < hclen; i++)
            clLens[CodeLengthOrder[i]] = (byte)_in.ReadBits(3);
        if (!_cl.Build(clLens, allowSingleIncomplete: false))
            throw DecodeErrors.Corrupt("Invalid code-length code.");

        var total = hlit + hdist;
        var lens = _lens.AsSpan(0, total);
        var i2 = 0;
        while (i2 < total)
        {
            var sym = _cl.Decode(_in);
            if (sym < 16)
            {
                lens[i2++] = (byte)sym;
                continue;
            }

            byte value = 0;
            int repeat;
            if (sym == 16)
            {
                if (i2 == 0)
                    throw DecodeErrors.Corrupt("Repeat code with no previous length.");
                value = lens[i2 - 1];
                repeat = 3 + (int)_in.ReadBits(2);
            }
            else if (sym == 17)
            {
                repeat = 3 + (int)_in.ReadBits(3);
            }
            else
            {
                repeat = 11 + (int)_in.ReadBits(7);
            }

            if (repeat > total - i2)
                throw DecodeErrors.Corrupt("Code-length repeat runs past the end.");
            lens.Slice(i2, repeat).Fill(value);
            i2 += repeat;
        }

        if (lens[EndOfBlock] == 0)
            throw DecodeErrors.Corrupt("Literal/length code has no end-of-block symbol.");
        if (!_lit.Build(lens[..hlit], allowSingleIncomplete: true))
            throw DecodeErrors.Corrupt("Invalid literal/length code.");
        if (!_dist.Build(lens[hlit..], allowSingleIncomplete: true))
            throw DecodeErrors.Corrupt("Invalid distance code.");
    }

    private void Codes(HuffmanDecoder lit, HuffmanDecoder dist)
    {
        var win = _win;
        while (true)
        {
            var sym = lit.Decode(_in);
            if (sym < 256)
            {
                if (_pos == BufferSize)
                    FlushAndSlide();
                CountOutput(1);
                win[_pos++] = (byte)sym;
                continue;
            }

            if (sym == EndOfBlock)
                return;

            sym -= 257;
            if (sym >= 29)
                throw DecodeErrors.Corrupt("Invalid length symbol.");
            var len = LengthBase[sym] + (int)_in.ReadBits(LengthExtra[sym]);

            var dsym = dist.Decode(_in);
            if (dsym >= DistCodes)
                throw DecodeErrors.Corrupt("Invalid distance symbol.");
            var d = DistBase[dsym] + (int)_in.ReadBits(DistExtra[dsym]);
            if (d > _total)
                throw DecodeErrors.Corrupt("Distance reaches before the start of the output.");

            CountOutput(len);
            if (_pos + len > BufferSize)
                FlushAndSlide();

            // After any slide at least min(total, 32 KiB) bytes of history stay in the buffer, and
            // d ≤ 32768 and d ≤ total, so the source index is never negative.
            var src = _pos - d;
            if (d >= len)
            {
                win.AsSpan(src, len).CopyTo(win.AsSpan(_pos));
                _pos += len;
            }
            else
            {
                // Overlapping copy: a distance shorter than the length repeats the last d bytes.
                for (var k = 0; k < len; k++)
                    win[_pos++] = win[src + k];
            }
        }
    }

    private void CountOutput(int n)
    {
        _total += n;
        if (_total > _maxOutput)
            throw DecodeErrors.LimitExceeded($"Output exceeds MaxOutputBytes ({_maxOutput}).");
    }

    private void FlushAndSlide()
    {
        Flush();
        if (_pos > WindowSize)
        {
            Buffer.BlockCopy(_win, _pos - WindowSize, _win, 0, WindowSize);
            _pos = WindowSize;
            _flushed = WindowSize;
        }
    }

    private void Flush()
    {
        var n = _pos - _flushed;
        if (n == 0)
            return;
        var data = _win.AsSpan(_flushed, n);
        if (_outStream is not null)
        {
            _outStream.Write(data);
        }
        else
        {
            if (n > _outArrayCapacity - _outArrayPos)
                throw DecodeErrors.Corrupt("Decoded data is larger than its declared size.");
            data.CopyTo(_outArray.AsSpan(_outArrayPos));
            _outArrayPos += n;
        }

        Checksum = _checksumKind switch
        {
            OutputChecksum.Crc32 => IO.Crc32.Update(Checksum, data),
            OutputChecksum.Adler32 => IO.Adler32.Update(Checksum, data),
            _ => Checksum,
        };
        _flushed = _pos;
    }

    private static HuffmanDecoder BuildFixed(byte[] lengths)
    {
        var d = new HuffmanDecoder();
        if (!d.Build(lengths, allowSingleIncomplete: false))
            throw new InvalidOperationException("Fixed Huffman table is invalid.");
        return d;
    }
}
