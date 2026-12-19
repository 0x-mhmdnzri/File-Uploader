namespace Compressor.Codecs.Deflate;

/// <summary>Constant tables from RFC 1951 §3.2.5–3.2.7.</summary>
internal static class DeflateTables
{
    public const int WindowSize = 32768;
    public const int MinMatch = 3;
    public const int MaxMatch = 258;
    public const int EndOfBlock = 256;
    public const int LitLenCodes = 286;   // 0..285 are valid; 286/287 exist only in the fixed code
    public const int DistCodes = 30;      // 0..29 are valid; 30/31 exist only in the fixed code
    public const int CodeLengthCodes = 19;
    public const int MaxStoredBlock = 65535;

    /// <summary>Order in which code-length code lengths are sent (RFC 1951 §3.2.7).</summary>
    public static ReadOnlySpan<byte> CodeLengthOrder => [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    public static ReadOnlySpan<ushort> LengthBase =>
        [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];

    public static ReadOnlySpan<byte> LengthExtra =>
        [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];

    public static ReadOnlySpan<ushort> DistBase =>
        [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073,
         4097, 6145, 8193, 12289, 16385, 24577];

    public static ReadOnlySpan<byte> DistExtra =>
        [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    /// <summary>Length (3..258) → length code index 0..28 (symbol = 257 + index).</summary>
    public static readonly byte[] LengthCodeOf = BuildLengthCodes();

    /// <summary>Distance − 1 (0..32767) → distance code 0..29.</summary>
    public static readonly byte[] DistCodeOf = BuildDistCodes();

    /// <summary>Fixed literal/length code lengths (RFC 1951 §3.2.6).</summary>
    public static readonly byte[] FixedLitLengths = BuildFixedLit();

    /// <summary>Fixed distance code lengths: all 32 codes are 5 bits.</summary>
    public static readonly byte[] FixedDistLengths = Enumerable.Repeat((byte)5, 32).ToArray();

    private static byte[] BuildLengthCodes()
    {
        var t = new byte[MaxMatch + 1];
        for (var code = 0; code < 29; code++)
        {
            var start = LengthBase[code];
            var end = code == 28 ? MaxMatch : start + (1 << LengthExtra[code]) - 1;
            for (var len = start; len <= end; len++)
                t[len] = (byte)code;
        }

        // 258 has its own code (28) although code 27 with 5 extra bits would also reach it.
        t[MaxMatch] = 28;
        return t;
    }

    private static byte[] BuildDistCodes()
    {
        var t = new byte[WindowSize];
        for (var code = 0; code < DistCodes; code++)
        {
            int start = DistBase[code] - 1;
            var end = start + (1 << DistExtra[code]);
            for (var d = start; d < end && d < WindowSize; d++)
                t[d] = (byte)code;
        }

        return t;
    }

    private static byte[] BuildFixedLit()
    {
        var l = new byte[288];
        for (var i = 0; i < 288; i++)
            l[i] = i switch { < 144 => 8, < 256 => 9, < 280 => 7, _ => 8 };
        return l;
    }
}
