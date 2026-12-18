using System.Buffers;
using System.Buffers.Binary;
using Compressor.Abstractions;
using Compressor.Match;

namespace Compressor.Codecs;

/// <summary>
/// LZSS: LZ77 with a flag bit per token, byte-aligned output and a large sliding window (64 KiB to
/// 8 MiB by level). No entropy coding, so it is fast to decode but compresses less than DEFLATE on text;
/// its window (up to 256× DEFLATE's) wins on data whose repeats are far apart.
/// </summary>
/// <remarks>
/// <code>
/// stream  := u8 version(=1)  u8 windowLog  block* 0x00
/// block   := 0x01 u32 rawLen raw[rawLen]                           (stored)
///          | 0x02 u32 rawLen u32 payloadLen payload[payloadLen]    (coded)
/// payload := (flags token{1..8})*    flags bit i (LSB first) = 1 → token i is a match
/// token   := literal byte | varint(len − 4) varint(dist − 1)
/// varint  := LEB128, at most 4 bytes
/// </code>
/// Matches may reach into earlier blocks (up to 2^windowLog bytes back). A block is stored when coding
/// does not shrink it; stored bytes still join the history.
/// </remarks>
public sealed class LzssCodec : IBlockCodec
{
    private const byte Version = 1;
    private const byte KindEnd = 0, KindStored = 1, KindCoded = 2;
    private const int MaxBlock = 256 * 1024;
    private const int MinMatch = 4;
    private const int MaxMatch = 1024;
    private const int MinWindowLog = 10, MaxWindowLog = 26;

    /// <summary>Shared instance; the codec is stateless.</summary>
    public static LzssCodec Instance { get; } = new();

    /// <inheritdoc />
    public CodecId Id => CodecId.Lzss;

    /// <inheritdoc />
    public string Name => "lzss";

    /// <inheritdoc />
    public void Compress(Stream input, Stream output, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var enc = new Encoder(options);
        output.Write([Version, (byte)enc.WindowLog]);
        var block = ArrayPool<byte>.Shared.Rent(MaxBlock);
        var coded = ArrayPool<byte>.Shared.Rent(MaxBlock);
        try
        {
            Span<byte> header = stackalloc byte[9];
            int n;
            while ((n = input.ReadAtLeast(block.AsSpan(0, MaxBlock), MaxBlock, throwOnEndOfStream: false)) > 0)
            {
                var len = enc.EncodeBlock(block.AsSpan(0, n), coded);
                var h = FillHeader(header, n, len);
                output.Write(h);
                output.Write(len < 0 ? block.AsSpan(0, n) : coded.AsSpan(0, len));
                if (n < MaxBlock)
                    break;
            }

            output.WriteByte(KindEnd);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(block);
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
        Span<byte> header = stackalloc byte[9];
        Read(input, header[..2]);
        var dec = new Decoder(header[0], header[1], limits);
        var payload = ArrayPool<byte>.Shared.Rent(MaxBlock);
        try
        {
            while (true)
            {
                Read(input, header[..1]);
                if (header[0] == KindEnd)
                    return;
                if (header[0] is not (KindStored or KindCoded))
                    throw DecodeErrors.Corrupt($"Unknown block kind {header[0]}.");
                Read(input, header[1..5]);
                var rawLen = ReadRawLen(header[1..]);
                var payloadLen = rawLen;
                if (header[0] == KindCoded)
                {
                    Read(input, header[5..9]);
                    payloadLen = ReadPayloadLen(header[5..], rawLen);
                }

                Read(input, payload.AsSpan(0, payloadLen));
                output.Write(dec.DecodeBlock(header[0] == KindStored, payload.AsSpan(0, payloadLen), rawLen));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
        }
    }

    /// <inheritdoc />
    public int GetMaxCompressedLength(int sourceLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourceLength);
        var blocks = (sourceLength + MaxBlock - 1) / MaxBlock;
        return checked(sourceLength + (5 * blocks) + 3);
    }

    /// <inheritdoc />
    public int CompressBlock(ReadOnlySpan<byte> source, Span<byte> destination, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (destination.Length < GetMaxCompressedLength(source.Length))
            throw new ArgumentException("Destination is smaller than GetMaxCompressedLength.", nameof(destination));
        var enc = new Encoder(options);
        destination[0] = Version;
        destination[1] = (byte)enc.WindowLog;
        var o = 2;
        var coded = ArrayPool<byte>.Shared.Rent(MaxBlock);
        try
        {
            Span<byte> header = stackalloc byte[9];
            while (!source.IsEmpty)
            {
                var chunk = source[..Math.Min(MaxBlock, source.Length)];
                var len = enc.EncodeBlock(chunk, coded);
                var h = FillHeader(header, chunk.Length, len);
                h.CopyTo(destination[o..]);
                o += h.Length;
                var body = len < 0 ? chunk : coded.AsSpan(0, len);
                body.CopyTo(destination[o..]);
                o += body.Length;
                source = source[chunk.Length..];
            }

            destination[o++] = KindEnd;
            return o;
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
        if (source.Length < 2)
            throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
        var dec = new Decoder(source[0], source[1], limits);
        source = source[2..];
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
            var rawLen = ReadRawLen(source[1..]);
            var headerLen = 5;
            var payloadLen = rawLen;
            if (kind == KindCoded)
            {
                if (source.Length < 9)
                    throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
                payloadLen = ReadPayloadLen(source[5..], rawLen);
                headerLen = 9;
            }

            if (source.Length - headerLen < payloadLen)
                throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
            if (rawLen > destination.Length - written)
                throw DecodeErrors.Corrupt("Decoded data is larger than the destination.");
            var block = dec.DecodeBlock(kind == KindStored, source.Slice(headerLen, payloadLen), rawLen);
            block.CopyTo(destination[written..]);
            written += rawLen;
            source = source[(headerLen + payloadLen)..];
        }
    }

    private static Span<byte> FillHeader(Span<byte> header, int rawLen, int codedLen)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(header[1..], (uint)rawLen);
        if (codedLen < 0)
        {
            header[0] = KindStored;
            return header[..5];
        }

        header[0] = KindCoded;
        BinaryPrimitives.WriteUInt32LittleEndian(header[5..], (uint)codedLen);
        return header;
    }

    private static int ReadRawLen(ReadOnlySpan<byte> s)
    {
        var v = BinaryPrimitives.ReadUInt32LittleEndian(s);
        if (v == 0 || v > MaxBlock)
            throw DecodeErrors.Corrupt($"Invalid block size {v}.");
        return (int)v;
    }

    private static int ReadPayloadLen(ReadOnlySpan<byte> s, int rawLen)
    {
        var v = BinaryPrimitives.ReadUInt32LittleEndian(s);
        if (v == 0 || v >= (uint)rawLen)
            throw DecodeErrors.Corrupt($"Invalid payload size {v}.");
        return (int)v;
    }

    private static void Read(Stream input, Span<byte> buffer)
    {
        if (input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) != buffer.Length)
            throw DecodeErrors.Corrupt("Unexpected end of compressed data.");
    }

    /// <summary>Encoder memory for a window: history buffer, match finder and block buffers.</summary>
    internal static long EncoderMemory(int windowLog) =>
        (1L << windowLog) + (2L * MaxBlock) + HashChainMatchFinder.MemoryBytes(windowLog, HashLogFor(windowLog)) + (2L * MaxBlock);

    private static int HashLogFor(int windowLog) => Math.Clamp(windowLog, 16, 20);

    private static int VarintLength(int v) => v < 1 << 7 ? 1 : v < 1 << 14 ? 2 : v < 1 << 21 ? 3 : 4;

    /// <summary>Per-stream encoder state: the history buffer and match finder persist across blocks.</summary>
    private sealed class Encoder
    {
        private readonly byte[] _buf;
        private readonly HashChainMatchFinder _finder;
        private readonly LzSearch _search;
        private int _len;
        private int _insertedUpTo;

        public Encoder(CompressionOptions options)
        {
            WindowLog = options.Level switch { <= 3 => 16, <= 6 => 20, _ => 23 };
            while (WindowLog > MinWindowLog && EncoderMemory(WindowLog) > options.MemoryBudgetBytes)
                WindowLog--;
            if (EncoderMemory(WindowLog) > options.MemoryBudgetBytes)
                throw new ArgumentOutOfRangeException(nameof(options), "Memory budget is too small for LZSS.");
            _buf = new byte[(1 << WindowLog) + (2 * MaxBlock)];
            _finder = new HashChainMatchFinder(WindowLog, HashLogFor(WindowLog));
            _search = LzSearch.ForLevel(options.Level) with { NiceLength = Math.Min(MaxMatch, LzSearch.ForLevel(options.Level).NiceLength * 4) };
        }

        public int WindowLog { get; }

        /// <summary>Codes one block into <paramref name="dst"/>; returns −1 if coding does not shrink it.</summary>
        public int EncodeBlock(ReadOnlySpan<byte> block, byte[] dst)
        {
            if (_len + block.Length > _buf.Length)
            {
                var keep = Math.Min(_len, 1 << WindowLog);
                var shift = _len - keep;
                Buffer.BlockCopy(_buf, shift, _buf, 0, keep);
                _len = keep;
                _finder.Slide(shift);
                _insertedUpTo = Math.Max(0, _insertedUpTo - shift);
            }

            var start = _len;
            block.CopyTo(_buf.AsSpan(start));
            _len += block.Length;
            var end = _len;

            // Coded output must be smaller than the raw block to be worth it.
            var limit = block.Length - 1;
            var o = 0;
            var flagPos = -1;
            var flagBit = 8;
            var p = start;
            var ok = true;
            while (p < end && ok)
            {
                InsertUpTo(p, end);
                var len = Find(p, end, out var dist);
                if (len > 0 && _search.Lazy && len < _search.LazyLimit && p + 1 < end)
                {
                    _finder.Insert(_buf, p);
                    _insertedUpTo = p + 1;
                    var len2 = Find(p + 1, end, out var dist2);
                    if (len2 > len)
                    {
                        ok = Token(dst, limit, ref o, ref flagPos, ref flagBit, false, _buf[p], 0, 0);
                        p++;
                        len = len2;
                        dist = dist2;
                    }
                }

                if (!ok)
                    break;
                if (len > 0)
                {
                    ok = Token(dst, limit, ref o, ref flagPos, ref flagBit, true, 0, len, dist);
                    p += len;
                }
                else
                {
                    ok = Token(dst, limit, ref o, ref flagPos, ref flagBit, false, _buf[p], 0, 0);
                    p++;
                }
            }

            return ok && p == end ? o : -1;
        }

        private void InsertUpTo(int to, int end)
        {
            var limit = Math.Min(to, end - 2);
            while (_insertedUpTo < limit)
                _finder.Insert(_buf, _insertedUpTo++);
        }

        private int Find(int p, int end, out int dist)
        {
            var len = _finder.FindLongest(_buf, p, Math.Min(MaxMatch, end - p), MinMatch,
                _search.ChainDepth, _search.NiceLength, out dist);

            // A match must cost fewer bytes than the literals it replaces.
            return len >= 2 + VarintLength(dist - 1) ? len : 0;
        }

        private static bool Token(byte[] dst, int limit, ref int o, ref int flagPos, ref int flagBit,
            bool match, byte literal, int len, int dist)
        {
            if (flagBit == 8)
            {
                if (o >= limit)
                    return false;
                flagPos = o++;
                dst[flagPos] = 0;
                flagBit = 0;
            }

            if (match)
            {
                dst[flagPos] |= (byte)(1 << flagBit);
                if (o + 8 > limit)
                    return false;
                o = WriteVarint(dst, o, len - MinMatch);
                o = WriteVarint(dst, o, dist - 1);
            }
            else
            {
                if (o >= limit)
                    return false;
                dst[o++] = literal;
            }

            flagBit++;
            return true;
        }

        private static int WriteVarint(byte[] dst, int o, int v)
        {
            while (v >= 0x80)
            {
                dst[o++] = (byte)(v | 0x80);
                v >>= 7;
            }

            dst[o++] = (byte)v;
            return o;
        }
    }

    /// <summary>Per-stream decoder state: the history buffer persists across blocks.</summary>
    private sealed class Decoder
    {
        private readonly byte[] _buf;
        private readonly int _window;
        private readonly long _maxOutput;
        private int _len;
        private long _total;

        public Decoder(byte version, byte windowLog, DecompressionLimits limits)
        {
            if (version != Version)
                throw DecodeErrors.Corrupt($"Unsupported LZSS version {version}.");
            if (windowLog is < MinWindowLog or > MaxWindowLog)
                throw DecodeErrors.Corrupt($"Invalid LZSS window log {windowLog}.");
            _window = 1 << windowLog;
            var memory = (long)_window + MaxBlock + MaxBlock;
            if (memory > limits.MaxMemoryBytes)
                throw DecodeErrors.LimitExceeded($"LZSS window needs {memory} bytes; limit is {limits.MaxMemoryBytes}.");
            _maxOutput = limits.MaxOutputBytes;
            _buf = new byte[_window + MaxBlock];
        }

        /// <summary>Decodes one block and returns its bytes (valid until the next call).</summary>
        public ReadOnlySpan<byte> DecodeBlock(bool stored, ReadOnlySpan<byte> payload, int rawLen)
        {
            _total += rawLen;
            if (_total > _maxOutput)
                throw DecodeErrors.LimitExceeded($"Output exceeds MaxOutputBytes ({_maxOutput}).");

            if (_len + rawLen > _buf.Length)
            {
                var keep = Math.Min(_len, _window);
                Buffer.BlockCopy(_buf, _len - keep, _buf, 0, keep);
                _len = keep;
            }

            var start = _len;
            var end = start + rawLen;
            if (stored)
            {
                payload.CopyTo(_buf.AsSpan(start));
                _len = end;
                return _buf.AsSpan(start, rawLen);
            }

            var p = start;
            var i = 0;
            while (p < end)
            {
                if (i >= payload.Length)
                    throw DecodeErrors.Corrupt("LZSS block is shorter than its declared size.");
                int flags = payload[i++];
                for (var bit = 0; bit < 8 && p < end; bit++)
                {
                    if ((flags & (1 << bit)) == 0)
                    {
                        if (i >= payload.Length)
                            throw DecodeErrors.Corrupt("Unexpected end of LZSS block.");
                        _buf[p++] = payload[i++];
                        continue;
                    }

                    var len = ReadVarint(payload, ref i) + MinMatch;
                    var dist = ReadVarint(payload, ref i) + 1;
                    if (len > end - p)
                        throw DecodeErrors.Corrupt("LZSS match runs past the end of its block.");
                    if (dist > p || dist > _window)
                        throw DecodeErrors.Corrupt("LZSS distance reaches before the start of the window.");
                    var src = p - dist;
                    if (dist >= len)
                    {
                        _buf.AsSpan(src, len).CopyTo(_buf.AsSpan(p));
                        p += len;
                    }
                    else
                    {
                        for (var k = 0; k < len; k++)
                            _buf[p++] = _buf[src + k];
                    }
                }
            }

            if (i != payload.Length)
                throw DecodeErrors.Corrupt("LZSS block has trailing bytes.");
            _len = end;
            return _buf.AsSpan(start, rawLen);
        }

        private static int ReadVarint(ReadOnlySpan<byte> s, ref int i)
        {
            var v = 0;
            for (var shift = 0; shift < 28; shift += 7)
            {
                if (i >= s.Length)
                    throw DecodeErrors.Corrupt("Unexpected end of LZSS block.");
                int b = s[i++];
                v |= (b & 0x7F) << shift;
                if (b < 0x80)
                    return v;
            }

            throw DecodeErrors.Corrupt("LZSS varint is too long.");
        }
    }
}
