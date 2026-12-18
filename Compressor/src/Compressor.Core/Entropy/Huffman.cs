using System.Runtime.CompilerServices;
using Compressor.Abstractions;
using Compressor.IO;

namespace Compressor.Entropy;

/// <summary>
/// Builds length-limited Huffman codes and canonical code words.
/// </summary>
/// <remarks>
/// <para>
/// Why Huffman compresses: a symbol with probability p ideally costs −log₂ p bits. Huffman picks
/// whole-bit lengths that minimize Σ freq·length, so frequent symbols get short codes. It loses up to
/// ~1 bit per symbol against the entropy when one symbol dominates (it can never spend less than 1 bit),
/// which is what arithmetic coding later fixes.
/// </para>
/// <para>
/// Formats cap the code length (DEFLATE: 15 bits) so decoders can use fixed-size tables. Plain Huffman
/// can exceed the cap on skewed inputs (Fibonacci-like frequencies), so lengths come from the
/// <b>package-merge</b> algorithm (Larmore &amp; Hirschberg, 1990), which finds the optimal code under
/// a length limit.
/// </para>
/// <para>
/// Canonical codes (RFC 1951 §3.2.2): given only the lengths, codes are assigned in order of
/// (length, symbol). So a format transmits just the lengths, never the tree.
/// </para>
/// </remarks>
internal static class HuffmanBuilder
{
    /// <summary>
    /// Computes optimal code lengths no longer than <paramref name="maxBits"/> for the given
    /// frequencies. Symbols with frequency 0 get length 0. With exactly one used symbol it gets length 1.
    /// The result always satisfies the Kraft equality Σ 2^-len = 1 when two or more symbols are used.
    /// </summary>
    public static void BuildLengths(ReadOnlySpan<int> freqs, Span<byte> lengths, int maxBits)
    {
        lengths.Clear();
        var n = freqs.Length;

        // Leaves sorted by (frequency, symbol): the symbol tie-break makes the output deterministic.
        var leaves = new int[n];
        var m = 0;
        for (var i = 0; i < n; i++)
        {
            if (freqs[i] > 0)
                leaves[m++] = i;
        }

        if (m == 0)
            return;
        if (m == 1)
        {
            lengths[leaves[0]] = 1;
            return;
        }

        if (m > 1 << maxBits)
            throw new ArgumentException($"{m} symbols cannot fit in codes of at most {maxBits} bits.");

        var f = freqs.ToArray();
        Array.Sort(leaves, 0, m, Comparer<int>.Create((a, b) => f[a] != f[b] ? f[a].CompareTo(f[b]) : a.CompareTo(b)));

        // Item pool. An item is either a leaf (Left = -1, Right = symbol) or a package of two items.
        var capacity = 2 * m * maxBits;
        var weight = new long[capacity];
        var left = new int[capacity];
        var right = new int[capacity];
        var count = 0;

        var leafItems = new int[m];
        for (var i = 0; i < m; i++)
        {
            weight[count] = f[leaves[i]];
            left[count] = -1;
            right[count] = leaves[i];
            leafItems[i] = count++;
        }

        // Level by level: list = merge(leaves, package(list)). Packaging pairs adjacent items, the
        // cheapest way to "spend" one more bit of depth on two items at once.
        var list = new int[2 * m];
        leafItems.CopyTo(list, 0);
        var listLen = m;
        var next = new int[2 * m];
        for (var level = 1; level < maxBits; level++)
        {
            var packages = listLen / 2;
            int li = 0, pi = 0, outLen = 0;
            var pkgStart = count;
            for (var k = 0; k < packages; k++)
            {
                var a = list[2 * k];
                var b = list[(2 * k) + 1];
                weight[count] = weight[a] + weight[b];
                left[count] = a;
                right[count] = b;
                count++;
            }

            while (li < m || pi < packages)
            {
                // Ties go to the leaf, which keeps the result deterministic.
                if (pi >= packages || (li < m && weight[leafItems[li]] <= weight[pkgStart + pi]))
                    next[outLen++] = leafItems[li++];
                else
                    next[outLen++] = pkgStart + pi++;
            }

            (list, next) = (next, list);
            listLen = outLen;
        }

        // Each appearance of a leaf in the first 2m−2 items adds one bit to that symbol's length.
        var stack = new int[capacity];
        for (var i = 0; i < 2 * m - 2; i++)
        {
            var sp = 0;
            stack[sp++] = list[i];
            while (sp > 0)
            {
                var it = stack[--sp];
                if (left[it] < 0)
                {
                    lengths[right[it]]++;
                }
                else
                {
                    stack[sp++] = left[it];
                    stack[sp++] = right[it];
                }
            }
        }
    }

    /// <summary>
    /// Assigns canonical codes (RFC 1951 §3.2.2) for <paramref name="lengths"/>, bit-reversed so an
    /// LSB-first writer emits them most-significant-bit first as DEFLATE requires.
    /// </summary>
    public static void AssignReversedCodes(ReadOnlySpan<byte> lengths, Span<ushort> codes)
    {
        Span<int> blCount = stackalloc int[16];
        Span<int> nextCode = stackalloc int[16];
        foreach (var l in lengths)
            blCount[l]++;
        blCount[0] = 0;
        var code = 0;
        for (var bits = 1; bits <= 15; bits++)
        {
            code = (code + blCount[bits - 1]) << 1;
            nextCode[bits] = code;
        }

        for (var s = 0; s < lengths.Length; s++)
        {
            var len = lengths[s];
            codes[s] = len == 0 ? (ushort)0 : (ushort)Reverse(nextCode[len]++, len);
        }
    }

    /// <summary>Reverses the low <paramref name="bits"/> bits of <paramref name="value"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Reverse(int value, int bits)
    {
        var r = 0;
        for (var i = 0; i < bits; i++)
        {
            r = (r << 1) | (value & 1);
            value >>= 1;
        }

        return r;
    }
}

/// <summary>
/// Table-driven canonical Huffman decoder for LSB-first streams. One table lookup per symbol: the
/// next <see cref="TableBits"/> input bits index an entry holding (symbol, code length). Codes shorter
/// than the table width fill every entry whose low bits match them.
/// </summary>
internal sealed class HuffmanDecoder
{
    public const int MaxBits = 15;

    // entry = symbol << 4 | length; 0 = no code (invalid input).
    private readonly int[] _table = new int[1 << MaxBits];

    /// <summary>Width of the lookup index in bits (the longest code length, at least 1).</summary>
    public int TableBits { get; private set; }

    /// <summary>
    /// Builds the table from code lengths. Returns false when the lengths do not describe a valid
    /// prefix code: over-subscribed (Kraft sum &gt; 1), or incomplete when that is not allowed.
    /// </summary>
    /// <param name="lengths">Code length per symbol, 0 = unused, at most 15.</param>
    /// <param name="allowSingleIncomplete">
    /// Accept an incomplete code only in the degenerate case of a single code of length 1
    /// (RFC 1951 allows this for distance codes; zlib also accepts it for literal/length codes).
    /// An all-zero code is also accepted; decoding any symbol from it then fails.
    /// </param>
    public bool Build(ReadOnlySpan<byte> lengths, bool allowSingleIncomplete)
    {
        Span<int> blCount = stackalloc int[MaxBits + 1];
        var max = 0;
        foreach (var l in lengths)
        {
            if (l > MaxBits)
                return false;
            blCount[l]++;
            if (l > max)
                max = l;
        }

        blCount[0] = 0;
        TableBits = Math.Max(max, 1);
        var size = 1 << TableBits;
        _table.AsSpan(0, size).Clear();
        if (max == 0)
            return true;

        // Kraft check: "left" counts unused code words at each length.
        var leftCodes = 1;
        for (var len = 1; len <= MaxBits; len++)
        {
            leftCodes = (leftCodes << 1) - blCount[len];
            if (leftCodes < 0)
                return false; // over-subscribed
        }

        if (leftCodes > 0 && !(allowSingleIncomplete && max == 1))
            return false; // incomplete

        Span<int> nextCode = stackalloc int[MaxBits + 1];
        var code = 0;
        for (var bits = 1; bits <= MaxBits; bits++)
        {
            code = (code + blCount[bits - 1]) << 1;
            nextCode[bits] = code;
        }

        for (var s = 0; s < lengths.Length; s++)
        {
            int len = lengths[s];
            if (len == 0)
                continue;
            var rev = HuffmanBuilder.Reverse(nextCode[len]++, len);
            var entry = (s << 4) | len;
            for (var i = rev; i < size; i += 1 << len)
                _table[i] = entry;
        }

        return true;
    }

    /// <summary>Decodes one symbol.</summary>
    /// <exception cref="InvalidDataException">The bits match no code, or the input ended.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Decode(LsbBitReader reader)
    {
        var e = _table[reader.PeekBits(TableBits)];
        if (e == 0)
            throw DecodeErrors.Corrupt("Invalid Huffman code.");
        reader.Consume(e & 15);
        return e >> 4;
    }
}
