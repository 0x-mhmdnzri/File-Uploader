using Compressor.Abstractions;
using Compressor.Codecs;
using Compressor.Codecs.Deflate;
using Compressor.Container;
using Compressor.IO;
using Compressor.Tests.Infrastructure;
using Xunit;

namespace Compressor.Tests;

/// <summary>
/// Hostile input: every decoder must end in InvalidDataException (or decode something), never another
/// exception, a hang or an unbounded allocation.
/// </summary>
public class MalformedInputTests
{
    public static IEnumerable<object[]> Codecs() =>
        new[] { "rle", "huffman", "lzss", "deflate" }.Select(c => new object[] { c });

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Truncated_streams_are_rejected(string codecName)
    {
        Assert.True(CodecRegistry.TryGet(codecName, out var codec));
        var compressed = CodecAssert.Compress(codec, TestData.Text(20_000));
        for (var cut = 0; cut < compressed.Length; cut += Math.Max(1, compressed.Length / 300))
        {
            var truncated = compressed[..cut];
            var ex = Record.Exception(() => CodecAssert.Decompress(codec, truncated));
            Assert.IsType<InvalidDataException>(ex);
        }
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Bit_flips_never_escape_as_other_exceptions(string codecName)
    {
        Assert.True(CodecRegistry.TryGet(codecName, out var codec));
        var original = CodecAssert.Compress(codec, TestData.Get("mixed"));
        var rng = new Random(codecName.Length * 7919);
        for (var trial = 0; trial < 400; trial++)
        {
            var bad = (byte[])original.Clone();
            var flips = rng.Next(1, 4);
            for (var f = 0; f < flips; f++)
                bad[rng.Next(bad.Length)] ^= (byte)(1 << rng.Next(8));
            CodecAssert.RejectsOrDecodes(codec, bad);
            CodecAssert.RejectsOrDecodes(codec, bad.AsSpan(0, rng.Next(bad.Length)).ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Random_garbage_is_rejected_quickly(string codecName)
    {
        Assert.True(CodecRegistry.TryGet(codecName, out var codec));
        for (var seed = 0; seed < 200; seed++)
            CodecAssert.RejectsOrDecodes(codec, TestData.Random(new Random(seed).Next(1, 3000), seed));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Output_limit_stops_decompression_bombs(string codecName)
    {
        Assert.True(CodecRegistry.TryGet(codecName, out var codec));
        var bomb = CodecAssert.Compress(codec, new byte[4 * 1024 * 1024], CompressionOptions.Default with { Level = 9 });
        var ex = Assert.Throws<InvalidDataException>(() =>
            CodecAssert.Decompress(codec, bomb, new DecompressionLimits { MaxOutputBytes = 1024 * 1024 }));
        Assert.Equal(DecodeFailure.LimitExceeded, DecodeErrors.GetFailure(ex));
    }

    [Fact]
    public void Framed_codec_rejects_huge_declared_block_size()
    {
        // kind=stored, rawLen=0x7FFFFFFF: must fail on the size, not try to allocate it.
        byte[] bad = [1, 0xFF, 0xFF, 0xFF, 0x7F];
        var ex = Assert.Throws<InvalidDataException>(() => CodecAssert.Decompress(RleCodec.Instance, bad));
        Assert.Contains("block size", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Deflate_rejects_block_type_3() => AssertCorrupt(Bits((1, 1), (3, 2)));

    [Fact]
    public void Deflate_rejects_stored_length_mismatch()
    {
        // final stored block, LEN=5, NLEN=5 (should be ~5)
        AssertCorrupt([0x01, 0x05, 0x00, 0x05, 0x00, 1, 2, 3, 4, 5]);
    }

    [Fact]
    public void Deflate_rejects_distance_before_start_of_output()
    {
        // Fixed block: length 3 (symbol 257, 7-bit code 0000001) then distance code 0 (dist 1) with no prior output.
        var codes = new ushort[288];
        Compressor.Entropy.HuffmanBuilder.AssignReversedCodes(DeflateTables.FixedLitLengths, codes);
        AssertCorrupt(Bits((1, 1), (1, 2), (codes[257], 7), (0, 5), (codes[256], 7)));
    }

    [Fact]
    public void Deflate_rejects_oversubscribed_dynamic_code()
    {
        // Dynamic block: HLIT=257, HDIST=1, HCLEN=4; code-length code lengths for 16,17,18,0 all 1 (over-subscribed: 4 codes of length 1).
        AssertCorrupt(Bits((1, 1), (2, 2), (0, 5), (0, 5), (0, 4), (1, 3), (1, 3), (1, 3), (1, 3)));
    }

    [Fact]
    public void Deflate_rejects_too_many_length_codes()
    {
        // HLIT field 30 → 287 codes > 286.
        AssertCorrupt(Bits((1, 1), (2, 2), (30, 5), (0, 5), (0, 4)));
    }

    [Fact]
    public void Deflate_rejects_missing_end_of_block_code()
    {
        // Code-length code: symbols 0 and 18 have length 1 (order: 16,17,18,0 → lengths 0,0,1,1).
        // Lengths: 18 with 7 extra bits → 11+127 = 138 zeros, again 119 zeros (=257 total) … then 1 for distance.
        // Simplest: all 257 literal lengths zero → no end-of-block.
        var bits = new List<(uint, int)> { (1, 1), (2, 2), (0, 5), (0, 5), (0, 4), (0, 3), (0, 3), (1, 3), (1, 3) };
        // Canonical codes for symbols 0 (len 1) and 18 (len 1): 0 → '0', 18 → '1'.
        bits.Add((1, 1)); bits.Add((127, 7)); // 138 zeros
        bits.Add((1, 1)); bits.Add((108, 7)); // 119 zeros → 257 total
        bits.Add((0, 1));                     // distance length 0
        AssertCorrupt(Bits([.. bits]));
    }

    [Fact]
    public void Gzip_and_zlib_reject_bad_checksums()
    {
        var data = TestData.Text(10_000);
        var gz = new MemoryStream();
        GzipFormat.Compress(new MemoryStream(data), gz, CompressionOptions.Default);
        var bad = gz.ToArray();
        bad[^6] ^= 1; // inside the CRC-32
        Assert.Throws<InvalidDataException>(() => GzipFormat.Decompress(new MemoryStream(bad), Stream.Null, DecompressionLimits.Default));

        var zl = new MemoryStream();
        ZlibFormat.Compress(new MemoryStream(data), zl, CompressionOptions.Default);
        bad = zl.ToArray();
        bad[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => ZlibFormat.Decompress(new MemoryStream(bad), Stream.Null, DecompressionLimits.Default));
        Assert.Throws<InvalidDataException>(() => ZlibFormat.Decompress(new MemoryStream([0x78, 0x00]), Stream.Null, DecompressionLimits.Default));
    }

    [Fact]
    public void Container_rejects_corruption_everywhere()
    {
        var data = TestData.Get("mixed").Concat(TestData.Text(40_000)).ToArray();
        var options = new CmpzOptions { Compression = CompressionOptions.Default with { BlockSize = 8192 } };
        var good = new MemoryStream();
        CmpzWriter.Compress(new MemoryStream(data), good, options);
        var bytes = good.ToArray();

        var rng = new Random(31);
        for (var trial = 0; trial < 300; trial++)
        {
            var bad = (byte[])bytes.Clone();
            bad[rng.Next(bad.Length)] ^= (byte)(1 << rng.Next(8));
            // A flip either is detected (checksum or structural check) or provably changed nothing
            // (e.g. DEFLATE padding bits after the end-of-block code). Wrong output is never accepted.
            var output = new MemoryStream();
            var ex = Record.Exception(() => CmpzReader.Decompress(new MemoryStream(bad), output, DecompressionLimits.Default));
            if (ex is null)
                Assert.Equal(data, output.ToArray());
            else
                Assert.IsType<InvalidDataException>(ex);

            output = new MemoryStream();
            ex = Record.Exception(() =>
            {
                using var s = CmpzReadStream.Open(new MemoryStream(bad), DecompressionLimits.Default);
                s.CopyTo(output);
            });
            if (ex is null)
                Assert.Equal(data, output.ToArray());
            else
                Assert.IsType<InvalidDataException>(ex);
        }

        for (var cut = 0; cut < bytes.Length; cut += 97)
        {
            var ex = Record.Exception(() => CmpzReader.Decompress(new MemoryStream(bytes[..cut]), new MemoryStream(), DecompressionLimits.Default));
            Assert.IsType<InvalidDataException>(ex);
        }
    }

    private static void AssertCorrupt(byte[] deflate)
    {
        var ex = Assert.Throws<InvalidDataException>(() => CodecAssert.Decompress(DeflateCodec.Instance, deflate));
        Assert.Equal(DecodeFailure.Corrupt, DecodeErrors.GetFailure(ex));
    }

    private static byte[] Bits(params (uint Value, int Bits)[] fields)
    {
        using var w = new LsbBitWriter(null);
        foreach (var (v, b) in fields)
            w.WriteBits(v, b);
        w.Finish();
        return w.WrittenSpan.ToArray();
    }
}
