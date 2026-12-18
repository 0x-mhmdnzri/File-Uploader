using System.Text;
using Compressor.Entropy;
using Compressor.IO;
using Xunit;

namespace Compressor.Tests;

public class BitIOTests
{
    [Fact]
    public void Lsb_writer_and_reader_round_trip_random_fields()
    {
        var rng = new Random(42);
        var fields = new (uint Value, int Bits)[20_000];
        for (var i = 0; i < fields.Length; i++)
        {
            var bits = rng.Next(0, 33);
            var value = bits == 0 ? 0u : (uint)(rng.NextInt64() & ((1L << bits) - 1));
            fields[i] = (value, bits);
        }

        using var w = new LsbBitWriter(null);
        foreach (var (v, b) in fields)
            w.WriteBits(v, b);
        w.Finish();
        var bytes = w.WrittenSpan.ToArray();

        var r = new LsbBitReader(bytes, 0, bytes.Length);
        foreach (var (v, b) in fields)
            Assert.Equal(v, r.ReadBits(b));
    }

    [Fact]
    public void Lsb_bit_order_matches_deflate()
    {
        using var w = new LsbBitWriter(null);
        w.WriteBits(1, 1);   // bit 0
        w.WriteBits(2, 2);   // bits 1-2 = 0b10
        w.Finish();
        Assert.Equal(new byte[] { 0b0000_0101 }, w.WrittenSpan.ToArray());
    }

    [Fact]
    public void Lsb_reader_over_stream_matches_array_reader()
    {
        var data = TestDataBytes();
        var fromArray = new LsbBitReader(data, 0, data.Length);
        var fromStream = new LsbBitReader(new TrickleStream(data), new byte[7]);
        var rng = new Random(5);
        for (var i = 0; i < 2000; i++)
        {
            var n = rng.Next(0, 17);
            Assert.Equal(fromArray.ReadBits(n), fromStream.ReadBits(n));
        }
    }

    [Fact]
    public void Lsb_reader_rejects_reading_past_the_end()
    {
        var r = new LsbBitReader([0xFF], 0, 1);
        Assert.Equal(0xFFu, r.ReadBits(8));
        Assert.Equal(0u, r.PeekBits(8)); // peeking past the end sees zeros...
        Assert.Throws<InvalidDataException>(() => r.Consume(1)); // ...but consuming them is corruption
    }

    [Fact]
    public void Lsb_aligned_bytes_follow_bits()
    {
        using var w = new LsbBitWriter(null);
        w.WriteBits(5, 3);
        w.AlignToByte();
        w.WriteAlignedBytes("hello"u8);
        w.Finish();
        var bytes = w.WrittenSpan.ToArray();
        var r = new LsbBitReader(bytes, 0, bytes.Length);
        Assert.Equal(5u, r.ReadBits(3));
        r.AlignToByte();
        var buf = new byte[5];
        r.ReadAlignedBytes(buf);
        Assert.Equal("hello", Encoding.ASCII.GetString(buf));
        Assert.True(r.IsAtEnd());
    }

    [Fact]
    public void Msb_writer_and_reader_round_trip()
    {
        var rng = new Random(9);
        var w = new MsbBitWriter();
        var fields = new List<(uint, int)>();
        for (var i = 0; i < 5000; i++)
        {
            var bits = rng.Next(0, 33);
            var v = bits == 0 ? 0u : (uint)(rng.NextInt64() & ((1L << bits) - 1));
            fields.Add((v, bits));
            w.WriteBits(v, bits);
        }

        var bytes = w.ToArray();
        var r = new MsbBitReader(bytes, 0, bytes.Length);
        foreach (var (v, b) in fields)
            Assert.Equal(v, r.ReadBits(b));
    }

    [Fact]
    public void Msb_bit_order_is_high_bit_first()
    {
        var w = new MsbBitWriter();
        w.WriteBits(1, 1);
        w.WriteBits(0, 6);
        w.WriteBits(1, 1);
        Assert.Equal(new byte[] { 0x81 }, w.ToArray());
    }

    private static byte[] TestDataBytes()
    {
        var b = new byte[4096];
        new Random(77).NextBytes(b);
        return b;
    }

    /// <summary>Returns at most 3 bytes per Read, to exercise refill boundaries.</summary>
    private sealed class TrickleStream(byte[] data) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 3));
    }
}

public class ChecksumTests
{
    [Fact]
    public void Crc32_matches_System_IO_Hashing()
    {
        var rng = new Random(1);
        for (var len = 0; len < 300; len += 7)
        {
            var data = new byte[len];
            rng.NextBytes(data);
            Assert.Equal(System.IO.Hashing.Crc32.HashToUInt32(data), Crc32.Update(0, data));
        }
    }

    [Fact]
    public void Crc32_is_incremental()
    {
        var data = Encoding.ASCII.GetBytes("The quick brown fox jumps over the lazy dog");
        Assert.Equal(0x414FA339u, Crc32.Update(0, data));
        Assert.Equal(0x414FA339u, Crc32.Update(Crc32.Update(0, data.AsSpan(0, 10)), data.AsSpan(10)));
    }

    [Fact]
    public void Crc32C_known_vector_and_hardware_matches_software()
    {
        Assert.Equal(0xE3069283u, Crc32C.Update(0, "123456789"u8));
        var rng = new Random(2);
        for (var len = 0; len < 300; len += 5)
        {
            var data = new byte[len];
            rng.NextBytes(data);
            Assert.Equal(Crc32C.UpdateSoftware(0, data), Crc32C.Update(0, data));
        }
    }

    [Fact]
    public void Adler32_known_vector()
    {
        Assert.Equal(0x11E60398u, Adler32.Update(1, "Wikipedia"u8));
        var big = new byte[100_000];
        Array.Fill(big, (byte)0xFF);
        // Long inputs cross the NMax modulo boundary; compare against a naive implementation.
        uint a = 1, b = 0;
        foreach (var x in big)
        {
            a = (a + x) % 65521;
            b = (b + a) % 65521;
        }

        Assert.Equal((b << 16) | a, Adler32.Update(1, big));
    }
}

public class HuffmanTests
{
    [Theory]
    [InlineData(15)]
    [InlineData(7)]
    [InlineData(9)]
    public void Lengths_satisfy_Kraft_equality_and_limit(int maxBits)
    {
        var rng = new Random(maxBits);
        for (var trial = 0; trial < 200; trial++)
        {
            var n = rng.Next(2, 288);
            if (n > 1 << maxBits)
                n = 1 << maxBits;
            var freq = new int[n];
            for (var i = 0; i < n; i++)
                freq[i] = rng.Next(4) == 0 ? 0 : rng.Next(1, 100_000);
            freq[0] = Math.Max(freq[0], 1);
            freq[1] = Math.Max(freq[1], 1);
            var lengths = new byte[n];
            HuffmanBuilder.BuildLengths(freq, lengths, maxBits);
            AssertKraft(freq, lengths, maxBits);
        }
    }

    [Fact]
    public void Fibonacci_frequencies_are_limited_to_15_bits()
    {
        // Unlimited Huffman would give this a 39-bit code.
        var freq = new int[40];
        freq[0] = freq[1] = 1;
        for (var i = 2; i < freq.Length; i++)
            freq[i] = Math.Min(freq[i - 1] + freq[i - 2], int.MaxValue / 2);
        var lengths = new byte[freq.Length];
        HuffmanBuilder.BuildLengths(freq, lengths, 15);
        AssertKraft(freq, lengths, 15);
    }

    [Fact]
    public void Package_merge_is_optimal_for_a_small_case()
    {
        // Frequencies 1,1,2,4: optimal unlimited lengths 3,3,2,1 (cost 16); with limit 2 all lengths are 2 (cost 16).
        var lengths = new byte[4];
        HuffmanBuilder.BuildLengths([1, 1, 2, 4], lengths, 15);
        Assert.Equal(new byte[] { 3, 3, 2, 1 }, lengths);
        HuffmanBuilder.BuildLengths([1, 1, 2, 4], lengths, 2);
        Assert.Equal(new byte[] { 2, 2, 2, 2 }, lengths);
    }

    [Fact]
    public void Decoder_rejects_oversubscribed_and_incomplete_codes()
    {
        var d = new HuffmanDecoder();
        Assert.False(d.Build([1, 1, 1], allowSingleIncomplete: true));     // over-subscribed
        Assert.False(d.Build([2, 2, 2], allowSingleIncomplete: false));    // incomplete
        Assert.True(d.Build([1, 0, 0], allowSingleIncomplete: true));      // single code, allowed
        Assert.False(d.Build([1, 0, 0], allowSingleIncomplete: false));
        Assert.True(d.Build([2, 2, 2, 2], allowSingleIncomplete: false));
        Assert.False(d.Build([16], allowSingleIncomplete: true));          // too long
    }

    [Fact]
    public void Canonical_codes_decode_back()
    {
        var lengths = new byte[] { 3, 3, 3, 3, 3, 2, 4, 4 }; // RFC 1951 §3.2.2 example
        var codes = new ushort[lengths.Length];
        HuffmanBuilder.AssignReversedCodes(lengths, codes);
        using var w = new LsbBitWriter(null);
        for (var s = 0; s < lengths.Length; s++)
            w.WriteBits(codes[s], lengths[s]);
        w.Finish();
        var bytes = w.WrittenSpan.ToArray();
        var d = new HuffmanDecoder();
        Assert.True(d.Build(lengths, false));
        var r = new LsbBitReader(bytes, 0, bytes.Length);
        for (var s = 0; s < lengths.Length; s++)
            Assert.Equal(s, d.Decode(r));
    }

    private static void AssertKraft(int[] freq, byte[] lengths, int maxBits)
    {
        long kraft = 0;
        for (var i = 0; i < freq.Length; i++)
        {
            if (freq[i] == 0)
            {
                Assert.Equal(0, lengths[i]);
                continue;
            }

            Assert.InRange(lengths[i], 1, maxBits);
            kraft += 1L << (maxBits - lengths[i]);
        }

        Assert.Equal(1L << maxBits, kraft);
    }
}
