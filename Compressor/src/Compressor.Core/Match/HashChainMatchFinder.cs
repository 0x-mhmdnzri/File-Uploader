using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Compressor.Match;

/// <summary>
/// LZ77 match finder: a hash table of 3-byte prefixes whose buckets are chained through a
/// window-sized "previous position" array.
/// </summary>
/// <remarks>
/// <para>
/// Why LZ77 compresses: real data repeats itself (words, markup, records, code). A back-reference
/// "copy <i>len</i> bytes from <i>dist</i> bytes ago" replaces a repeat with a few bits, which pays
/// off once a repeat is longer than the reference costs.
/// </para>
/// <para>
/// Every position is inserted under the hash of its next 3 bytes, so all earlier positions starting
/// with the same 3 bytes are linked newest-first. A search walks at most <c>chainDepth</c> links; that
/// bound is what keeps compression time linear on pathological input such as a run of zeros, where
/// every position shares one bucket.
/// </para>
/// <para>
/// Positions are indices into the caller's buffer, stored +1 so 0 means "empty". When the caller
/// slides its buffer it calls <see cref="Slide"/> to rebase every stored position.
/// </para>
/// </remarks>
internal sealed class HashChainMatchFinder
{
    private readonly int[] _head;
    private readonly int[] _prev;
    private readonly int _hashShift;
    private readonly int _windowMask;

    /// <param name="windowLog">log₂ of the window (the farthest distance a match may reach).</param>
    /// <param name="hashLog">log₂ of the hash table size.</param>
    public HashChainMatchFinder(int windowLog, int hashLog)
    {
        WindowSize = 1 << windowLog;
        _windowMask = WindowSize - 1;
        _prev = new int[WindowSize];
        _head = new int[1 << hashLog];
        _hashShift = 32 - hashLog;
    }

    /// <summary>Largest distance a match can have.</summary>
    public int WindowSize { get; }

    /// <summary>Bytes of memory the tables use (for budget checks).</summary>
    public static long MemoryBytes(int windowLog, int hashLog) => (4L << windowLog) + (4L << hashLog);

    /// <summary>Records position <paramref name="p"/>; requires <c>p + 3 ≤ buffer length in use</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Insert(byte[] buf, int p)
    {
        var h = Hash(buf, p);
        _prev[p & _windowMask] = _head[h];
        _head[h] = p + 1;
    }

    /// <summary>
    /// Finds the longest match for position <paramref name="p"/> (which must not be inserted yet)
    /// against earlier positions within <see cref="WindowSize"/>.
    /// </summary>
    /// <param name="buf">The buffer; bytes before <paramref name="p"/> are history.</param>
    /// <param name="p">Current position.</param>
    /// <param name="maxLen">Longest match allowed (bounded by the bytes available after <paramref name="p"/>).</param>
    /// <param name="minLen">Shortest match worth reporting.</param>
    /// <param name="chainDepth">Maximum candidates examined.</param>
    /// <param name="niceLen">Stop searching once a match this long is found.</param>
    /// <param name="dist">Distance of the match found (≥ 1).</param>
    /// <returns>Match length, or 0 if none of at least <paramref name="minLen"/>.</returns>
    public int FindLongest(byte[] buf, int p, int maxLen, int minLen, int chainDepth, int niceLen, out int dist)
    {
        dist = 0;
        if (maxLen < minLen)
            return 0;

        var best = minLen - 1;
        var limit = p - WindowSize;
        var cur = _head[Hash(buf, p)] - 1;
        while (cur >= 0 && cur > limit && chainDepth-- > 0)
        {
            // Cheap reject: a longer match must agree at index best (the byte that would extend it).
            if (buf[cur + best] == buf[p + best] && buf[cur] == buf[p])
            {
                var len = MatchLength(buf, cur, p, maxLen);
                if (len > best)
                {
                    best = len;
                    dist = p - cur;
                    if (len >= niceLen || len == maxLen)
                        break;
                }
            }

            var next = _prev[cur & _windowMask] - 1;
            if (next >= cur)
                break; // slot was reused by a newer position: the chain is stale from here
            cur = next;
        }

        return best >= minLen ? best : 0;
    }

    /// <summary>Rebases positions after the caller discarded the first <paramref name="shift"/> bytes of its buffer.</summary>
    public void Slide(int shift)
    {
        Rebase(_head, shift);
        Rebase(_prev, shift);
    }

    private static void Rebase(int[] table, int shift)
    {
        for (var i = 0; i < table.Length; i++)
        {
            var v = table[i] - shift;
            table[i] = v > 0 ? v : 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Hash(byte[] b, int p)
    {
        // Multiplicative (Fibonacci) hashing of the 3-byte prefix; the top bits are best mixed.
        var v = (uint)(b[p] | (b[p + 1] << 8) | (b[p + 2] << 16));
        return (int)((v * 2654435761u) >> _hashShift);
    }

    /// <summary>Length of the common prefix of buf[a..] and buf[b..], up to <paramref name="max"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int MatchLength(byte[] buf, int a, int b, int max)
    {
        var len = 0;
        var span = buf.AsSpan();

        // 8 bytes per step: XOR the words; the lowest set bit marks the first differing byte.
        while (len + 8 <= max)
        {
            var x = BinaryPrimitives.ReadUInt64LittleEndian(span[(a + len)..]) ^
                    BinaryPrimitives.ReadUInt64LittleEndian(span[(b + len)..]);
            if (x != 0)
                return len + (BitOperations.TrailingZeroCount(x) >> 3);
            len += 8;
        }

        while (len < max && buf[a + len] == buf[b + len])
            len++;
        return len;
    }
}

/// <summary>How hard an LZ parser searches at a given level.</summary>
/// <param name="ChainDepth">Candidates examined per position.</param>
/// <param name="NiceLength">Stop searching at a match this long.</param>
/// <param name="Lazy">Defer a match by one byte when the next position matches longer.</param>
/// <param name="LazyLimit">Skip the lazy check when the current match is already this long.</param>
internal readonly record struct LzSearch(int ChainDepth, int NiceLength, bool Lazy, int LazyLimit)
{
    /// <summary>Search effort for levels 1–9 (shaped like zlib's table; tuned by measurement later).</summary>
    public static LzSearch ForLevel(int level) => level switch
    {
        1 => new(4, 8, false, 0),
        2 => new(8, 16, false, 0),
        3 => new(16, 32, false, 0),
        4 => new(16, 32, true, 16),
        5 => new(32, 64, true, 32),
        6 => new(128, 128, true, 128),
        7 => new(256, 258, true, 258),
        8 => new(1024, 258, true, 258),
        _ => new(4096, 258, true, 258),
    };
}
