using System.Buffers.Binary;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Compressor.IO;

/// <summary>
/// CRC-32 (IEEE 802.3, reflected polynomial 0xEDB88320), as used by gzip (RFC 1952) and ZIP.
/// Software slicing-by-8: eight 256-entry tables let one loop iteration fold 8 input bytes.
/// </summary>
public static class Crc32
{
    private static readonly uint[] Table = SliceTables.Build(0xEDB88320u);

    /// <summary>
    /// Continues a CRC. Start with 0; pass the previous return value to append more data. Pre- and
    /// post-inversion are handled inside, so the value is the standard CRC at every step.
    /// </summary>
    public static uint Update(uint crc, ReadOnlySpan<byte> data) => ~SliceTables.Update(Table, ~crc, data);
}

/// <summary>
/// CRC-32C (Castagnoli, reflected polynomial 0x82F63B78). Used for container block checksums because
/// it has better error detection than CRC-32 on large blocks and has instructions on x86 (SSE4.2) and
/// ARMv8. Falls back to slicing-by-8 elsewhere; both give identical results.
/// </summary>
public static class Crc32C
{
    private static readonly uint[] Table = SliceTables.Build(0x82F63B78u);

    /// <summary>Continues a CRC-32C. Start with 0.</summary>
    public static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        var c = ~crc;
        if (Sse42.X64.IsSupported)
        {
            var c64 = (ulong)c;
            while (data.Length >= 8)
            {
                c64 = Sse42.X64.Crc32(c64, BinaryPrimitives.ReadUInt64LittleEndian(data));
                data = data[8..];
            }

            c = (uint)c64;
            foreach (var b in data)
                c = Sse42.Crc32(c, b);
            return ~c;
        }

        if (System.Runtime.Intrinsics.Arm.Crc32.Arm64.IsSupported)
        {
            while (data.Length >= 8)
            {
                c = System.Runtime.Intrinsics.Arm.Crc32.Arm64.ComputeCrc32C(c, BinaryPrimitives.ReadUInt64LittleEndian(data));
                data = data[8..];
            }

            foreach (var b in data)
                c = System.Runtime.Intrinsics.Arm.Crc32.ComputeCrc32C(c, b);
            return ~c;
        }

        return ~SliceTables.Update(Table, c, data);
    }

    /// <summary>The software path, exposed so tests can prove it matches the hardware path.</summary>
    internal static uint UpdateSoftware(uint crc, ReadOnlySpan<byte> data) => ~SliceTables.Update(Table, ~crc, data);
}

/// <summary>Adler-32 (RFC 1950), the zlib trailer checksum.</summary>
public static class Adler32
{
    private const uint Mod = 65521;

    // Largest n such that 255·n·(n+1)/2 + (n+1)·(Mod−1) fits in 32 bits: sums can run that long
    // before a modulo is needed.
    private const int NMax = 5552;

    /// <summary>Continues an Adler-32. Start with 1.</summary>
    public static uint Update(uint adler, ReadOnlySpan<byte> data)
    {
        uint a = adler & 0xFFFF, b = adler >> 16;
        while (!data.IsEmpty)
        {
            var n = Math.Min(data.Length, NMax);
            foreach (var x in data[..n])
            {
                a += x;
                b += a;
            }

            a %= Mod;
            b %= Mod;
            data = data[n..];
        }

        return (b << 16) | a;
    }
}

/// <summary>Shared slicing-by-8 table builder and loop for reflected CRC-32 polynomials.</summary>
internal static class SliceTables
{
    public static uint[] Build(uint poly)
    {
        var t = new uint[8 * 256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (c >> 1) ^ poly : c >> 1;
            t[i] = c;
        }

        // t[k*256 + i] is the CRC of byte i followed by k zero bytes.
        for (var k = 1; k < 8; k++)
        {
            for (var i = 0; i < 256; i++)
            {
                var prev = t[((k - 1) * 256) + i];
                t[(k * 256) + i] = (prev >> 8) ^ t[prev & 0xFF];
            }
        }

        return t;
    }

    /// <summary>Raw register update (no inversion).</summary>
    public static uint Update(uint[] t, uint c, ReadOnlySpan<byte> data)
    {
        while (data.Length >= 8)
        {
            var lo = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ c;
            var hi = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            c = t[(7 * 256) + (lo & 0xFF)] ^ t[(6 * 256) + ((lo >> 8) & 0xFF)] ^
                t[(5 * 256) + ((lo >> 16) & 0xFF)] ^ t[(4 * 256) + (lo >> 24)] ^
                t[(3 * 256) + (hi & 0xFF)] ^ t[(2 * 256) + ((hi >> 8) & 0xFF)] ^
                t[256 + ((hi >> 16) & 0xFF)] ^ t[hi >> 24];
            data = data[8..];
        }

        foreach (var b in data)
            c = (c >> 8) ^ t[(c ^ b) & 0xFF];
        return c;
    }
}
