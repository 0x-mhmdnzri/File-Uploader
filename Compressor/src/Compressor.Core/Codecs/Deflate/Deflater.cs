using Compressor.Entropy;
using Compressor.IO;
using Compressor.Match;
using static Compressor.Codecs.Deflate.DeflateTables;

namespace Compressor.Codecs.Deflate;

/// <summary>
/// DEFLATE encoder (RFC 1951). Input arrives in chunks of up to <see cref="ChunkSize"/> bytes; each
/// chunk becomes one DEFLATE block of whichever type is smallest (stored, fixed or dynamic Huffman),
/// computed exactly before writing. Matches reach back across chunks into a 32 KiB history.
/// </summary>
/// <remarks>
/// DEFLATE = LZ77 (to remove repeats) + Huffman (to code what is left by frequency). Lengths and
/// distances are split into a Huffman-coded bucket plus raw "extra bits", which is how 258 lengths and
/// 32768 distances fit into small alphabets (29 and 30 codes).
/// </remarks>
internal sealed class Deflater : IDisposable
{
    /// <summary>Largest input per block; also the largest stored block, so a stored fallback is one block.</summary>
    public const int ChunkSize = MaxStoredBlock;

    private const int WindowLog = 15;
    private const int HashLog = 15;
    private const int TooFar = 4096; // a 3-byte match farther than this costs more than 3 literals

    private static readonly ushort[] FixedLitCodes = ReversedCodes(FixedLitLengths);
    private static readonly ushort[] FixedDistCodes = ReversedCodes(FixedDistLengths);

    private readonly byte[] _buf = new byte[WindowSize + (2 * ChunkSize)];
    private readonly HashChainMatchFinder _finder = new(WindowLog, HashLog);
    private readonly LzSearch _search;
    private readonly LsbBitWriter _writer;
    private readonly int[] _tokens = new int[ChunkSize];
    private readonly int[] _litFreq = new int[LitLenCodes];
    private readonly int[] _distFreq = new int[DistCodes];

    // Scratch for block construction (per block, never per symbol).
    private readonly byte[] _litLens = new byte[LitLenCodes];
    private readonly byte[] _distLens = new byte[DistCodes];
    private readonly ushort[] _litCodes = new ushort[LitLenCodes];
    private readonly ushort[] _distCodes = new ushort[DistCodes];
    private readonly byte[] _clSyms = new byte[LitLenCodes + DistCodes];
    private readonly byte[] _clExtra = new byte[LitLenCodes + DistCodes];

    private int _len;          // valid bytes in _buf
    private int _insertedUpTo; // positions below this are in the match finder
    private int _tokenCount;
    private bool _finalWritten;

    /// <param name="sink">Stream to write to, or null to keep the output in memory (<see cref="Output"/>).</param>
    /// <param name="level">1 (fastest) to 9 (smallest).</param>
    public Deflater(Stream? sink, int level)
    {
        _search = LzSearch.ForLevel(level);
        _writer = new LsbBitWriter(sink);
    }

    /// <summary>The compressed bytes when created without a sink, after <see cref="Finish"/>.</summary>
    public ReadOnlySpan<byte> Output => _writer.WrittenSpan;

    /// <summary>Total compressed bits written so far.</summary>
    public long BitPosition => _writer.BitPosition;

    /// <summary>Compresses one chunk as one block. Exactly one call must pass <paramref name="final"/> = true, last.</summary>
    public void Write(ReadOnlySpan<byte> chunk, bool final)
    {
        if (_finalWritten)
            throw new InvalidOperationException("The final block was already written.");
        if (chunk.Length > ChunkSize)
            throw new ArgumentOutOfRangeException(nameof(chunk), "Chunk is larger than ChunkSize.");

        if (_len + chunk.Length > _buf.Length)
            Slide();

        var start = _len;
        chunk.CopyTo(_buf.AsSpan(start));
        _len += chunk.Length;

        Array.Clear(_litFreq);
        Array.Clear(_distFreq);
        _tokenCount = 0;
        if (_search.Lazy)
            TokenizeLazy(start, _len);
        else
            TokenizeGreedy(start, _len);
        _litFreq[EndOfBlock] = 1;

        WriteBlock(final, start, _len);
        _finalWritten = final;
    }

    /// <summary>Flushes the last partial byte. Call after the final block.</summary>
    public void Finish()
    {
        if (!_finalWritten)
            throw new InvalidOperationException("No final block was written.");
        _writer.Finish();
    }

    /// <inheritdoc />
    public void Dispose() => _writer.Dispose();

    private void Slide()
    {
        var keep = Math.Min(_len, WindowSize);
        var shift = _len - keep;
        Buffer.BlockCopy(_buf, shift, _buf, 0, keep);
        _len = keep;
        _finder.Slide(shift);
        _insertedUpTo = Math.Max(0, _insertedUpTo - shift);
    }

    private void InsertUpTo(int to, int end)
    {
        // A position needs 3 bytes for its hash, all inside the data seen so far.
        var limit = Math.Min(to, end - 2);
        while (_insertedUpTo < limit)
            _finder.Insert(_buf, _insertedUpTo++);
    }

    private int Find(int p, int end, out int dist)
    {
        var avail = end - p;
        if (avail < MinMatch)
        {
            dist = 0;
            return 0;
        }

        var len = _finder.FindLongest(_buf, p, Math.Min(MaxMatch, avail), MinMatch,
            _search.ChainDepth, _search.NiceLength, out dist);
        return len == MinMatch && dist > TooFar ? 0 : len;
    }

    private void TokenizeGreedy(int start, int end)
    {
        var p = start;
        while (p < end)
        {
            InsertUpTo(p, end);
            var len = Find(p, end, out var dist);
            if (len >= MinMatch)
            {
                EmitMatch(len, dist);
                p += len;
            }
            else
            {
                EmitLiteral(_buf[p]);
                p++;
            }
        }
    }

    /// <summary>
    /// Lazy matching: before taking a match at p−1, look at p. If p has a longer match, emit p−1 as a
    /// literal instead. This fixes greedy parsing's classic mistake of grabbing a short match that
    /// hides a longer one starting one byte later.
    /// </summary>
    private void TokenizeLazy(int start, int end)
    {
        var p = start;
        var havePrev = false;
        int prevLen = 0, prevDist = 0;
        while (p < end)
        {
            InsertUpTo(p, end);
            int curLen = 0, curDist = 0;
            if (!(havePrev && prevLen >= _search.LazyLimit))
                curLen = Find(p, end, out curDist);

            if (havePrev && prevLen >= MinMatch && curLen <= prevLen)
            {
                EmitMatch(prevLen, prevDist);
                p = p - 1 + prevLen;
                havePrev = false;
                prevLen = 0;
                continue;
            }

            if (havePrev)
                EmitLiteral(_buf[p - 1]);
            havePrev = true;
            prevLen = curLen;
            prevDist = curDist;
            p++;
        }

        if (havePrev)
        {
            if (prevLen >= MinMatch)
                EmitMatch(prevLen, prevDist);
            else
                EmitLiteral(_buf[p - 1]);
        }
    }

    private void EmitLiteral(byte b)
    {
        _tokens[_tokenCount++] = b; // distance 0 marks a literal
        _litFreq[b]++;
    }

    private void EmitMatch(int len, int dist)
    {
        _tokens[_tokenCount++] = (dist << 9) | len;
        _litFreq[257 + LengthCodeOf[len]]++;
        _distFreq[DistCodeOf[dist - 1]]++;
    }

    private void WriteBlock(bool final, int start, int end)
    {
        // Dynamic code: lengths from real frequencies, with at least two codes per tree so every
        // decoder (zlib rejects some single-code trees) accepts it.
        BuildLengths(_litFreq, _litLens, 15);
        BuildLengths(_distFreq, _distLens, 15);

        var hlit = LitLenCodes;
        while (hlit > 257 && _litLens[hlit - 1] == 0)
            hlit--;
        var hdist = DistCodes;
        while (hdist > 1 && _distLens[hdist - 1] == 0)
            hdist--;

        Span<int> clFreq = stackalloc int[CodeLengthCodes];
        var clCount = RunLengthCodeLengths(hlit, hdist, clFreq);
        Span<byte> clLens = stackalloc byte[CodeLengthCodes];
        BuildLengths(clFreq, clLens, 7);
        var hclen = CodeLengthCodes;
        while (hclen > 4 && clLens[CodeLengthOrder[hclen - 1]] == 0)
            hclen--;

        long headerBits = 5 + 5 + 4 + (3L * hclen);
        for (var i = 0; i < CodeLengthCodes; i++)
            headerBits += (long)clFreq[i] * clLens[i];
        headerBits += (2L * clFreq[16]) + (3L * clFreq[17]) + (7L * clFreq[18]);

        var dynamicBits = 3 + headerBits + DataBits(_litLens, _distLens);
        var fixedBits = 3 + DataBits(FixedLitLengths, FixedDistLengths);
        var n = end - start;
        var pad = (int)((8 - ((_writer.BitPosition + 3) & 7)) & 7);
        var storedBits = 3L + pad + 32 + (8L * n);

        var finalBit = final ? 1u : 0u;
        if (storedBits <= fixedBits && storedBits <= dynamicBits)
        {
            _writer.WriteBits(finalBit, 1);
            _writer.WriteBits(0, 2);
            _writer.AlignToByte();
            _writer.WriteBits((uint)n, 16);
            _writer.WriteBits((uint)n ^ 0xFFFF, 16);
            _writer.WriteAlignedBytes(_buf.AsSpan(start, n));
        }
        else if (fixedBits <= dynamicBits)
        {
            _writer.WriteBits(finalBit, 1);
            _writer.WriteBits(1, 2);
            WriteData(FixedLitCodes, FixedLitLengths, FixedDistCodes, FixedDistLengths);
        }
        else
        {
            _writer.WriteBits(finalBit, 1);
            _writer.WriteBits(2, 2);
            _writer.WriteBits((uint)(hlit - 257), 5);
            _writer.WriteBits((uint)(hdist - 1), 5);
            _writer.WriteBits((uint)(hclen - 4), 4);
            for (var i = 0; i < hclen; i++)
                _writer.WriteBits(clLens[CodeLengthOrder[i]], 3);

            Span<ushort> clCodes = stackalloc ushort[CodeLengthCodes];
            HuffmanBuilder.AssignReversedCodes(clLens, clCodes);
            for (var i = 0; i < clCount; i++)
            {
                int s = _clSyms[i];
                _writer.WriteBits(clCodes[s], clLens[s]);
                switch (s)
                {
                    case 16: _writer.WriteBits(_clExtra[i], 2); break;
                    case 17: _writer.WriteBits(_clExtra[i], 3); break;
                    case 18: _writer.WriteBits(_clExtra[i], 7); break;
                }
            }

            HuffmanBuilder.AssignReversedCodes(_litLens, _litCodes);
            HuffmanBuilder.AssignReversedCodes(_distLens, _distCodes);
            WriteData(_litCodes, _litLens, _distCodes, _distLens);
        }
    }

    private long DataBits(ReadOnlySpan<byte> litLens, ReadOnlySpan<byte> distLens)
    {
        long bits = 0;
        for (var s = 0; s < LitLenCodes; s++)
            bits += (long)_litFreq[s] * litLens[s];
        for (var lc = 0; lc < 29; lc++)
            bits += (long)_litFreq[257 + lc] * LengthExtra[lc];
        for (var d = 0; d < DistCodes; d++)
            bits += (long)_distFreq[d] * (distLens[d] + DistExtra[d]);
        return bits;
    }

    private void WriteData(ReadOnlySpan<ushort> litCodes, ReadOnlySpan<byte> litLens,
        ReadOnlySpan<ushort> distCodes, ReadOnlySpan<byte> distLens)
    {
        var w = _writer;
        for (var i = 0; i < _tokenCount; i++)
        {
            var t = _tokens[i];
            var dist = t >> 9;
            var v = t & 511;
            if (dist == 0)
            {
                w.WriteBits(litCodes[v], litLens[v]);
                continue;
            }

            int lc = LengthCodeOf[v];
            w.WriteBits(litCodes[257 + lc], litLens[257 + lc]);
            w.WriteBits((uint)(v - LengthBase[lc]), LengthExtra[lc]);
            int dc = DistCodeOf[dist - 1];
            w.WriteBits(distCodes[dc], distLens[dc]);
            w.WriteBits((uint)(dist - DistBase[dc]), DistExtra[dc]);
        }

        w.WriteBits(litCodes[EndOfBlock], litLens[EndOfBlock]);
    }

    /// <summary>
    /// Run-length codes the concatenated literal/length and distance code lengths with symbols
    /// 16 (repeat previous 3–6×), 17 (3–10 zeros) and 18 (11–138 zeros). Returns the symbol count.
    /// </summary>
    private int RunLengthCodeLengths(int hlit, int hdist, Span<int> clFreq)
    {
        var total = hlit + hdist;
        var count = 0;
        var i = 0;
        while (i < total)
        {
            var v = LengthAt(i, hlit);
            var run = 1;
            while (i + run < total && LengthAt(i + run, hlit) == v)
                run++;
            i += run;

            if (v == 0)
            {
                while (run >= 11)
                {
                    var r = Math.Min(run, 138);
                    Add(18, r - 11, ref count, clFreq);
                    run -= r;
                }

                if (run >= 3)
                {
                    Add(17, run - 3, ref count, clFreq);
                    run = 0;
                }
            }
            else
            {
                Add(v, 0, ref count, clFreq);
                run--;
                while (run >= 3)
                {
                    var r = Math.Min(run, 6);
                    Add(16, r - 3, ref count, clFreq);
                    run -= r;
                }
            }

            while (run-- > 0)
                Add(v, 0, ref count, clFreq);
        }

        return count;
    }

    private byte LengthAt(int i, int hlit) => i < hlit ? _litLens[i] : _distLens[i - hlit];

    private void Add(int sym, int extra, ref int count, Span<int> clFreq)
    {
        _clSyms[count] = (byte)sym;
        _clExtra[count] = (byte)extra;
        count++;
        clFreq[sym]++;
    }

    /// <summary>Length-limited lengths, forcing at least two used symbols so the code is complete.</summary>
    private static void BuildLengths(ReadOnlySpan<int> freq, Span<byte> lengths, int maxBits)
    {
        Span<int> f = stackalloc int[freq.Length];
        freq.CopyTo(f);
        var used = 0;
        foreach (var x in f)
        {
            if (x > 0)
                used++;
        }

        for (var s = 0; used < 2 && s < f.Length; s++)
        {
            if (f[s] == 0)
            {
                f[s] = 1;
                used++;
            }
        }

        HuffmanBuilder.BuildLengths(f, lengths, maxBits);
    }

    private static ushort[] ReversedCodes(byte[] lengths)
    {
        var codes = new ushort[lengths.Length];
        HuffmanBuilder.AssignReversedCodes(lengths, codes);
        return codes;
    }
}
