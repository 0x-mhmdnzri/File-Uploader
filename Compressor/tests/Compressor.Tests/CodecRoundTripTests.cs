using Compressor.Abstractions;
using Compressor.Codecs;
using Compressor.Codecs.Deflate;
using Compressor.Tests.Infrastructure;
using FsCheck.Xunit;
using Xunit;

namespace Compressor.Tests;

public class CodecRoundTripTests
{
    public static IEnumerable<object[]> CodecsCorpusLevels()
    {
        foreach (var codec in new[] { "rle", "huffman", "lzss", "deflate" })
        {
            foreach (var level in new[] { 1, 6, 9 })
            {
                foreach (var (name, _) in TestData.Corpus())
                    yield return [codec, level, name];
            }
        }
    }

    [Theory]
    [MemberData(nameof(CodecsCorpusLevels))]
    public void Round_trips(string codecName, int level, string input)
    {
        Assert.True(CodecRegistry.TryGet(codecName, out var codec));
        var data = TestData.Get(input);
        var compressed = CodecAssert.RoundTrips(codec, data, CompressionOptions.Default with { Level = level });
        if (codec is IBlockCodec block)
            Assert.True(compressed.Length <= block.GetMaxCompressedLength(data.Length));
    }

    [Theory]
    [InlineData("rle")]
    [InlineData("huffman")]
    [InlineData("lzss")]
    [InlineData("deflate")]
    public void Random_data_expands_by_at_most_the_documented_bound(string codecName)
    {
        Assert.True(CodecRegistry.TryGet(codecName, out var codec));
        var data = TestData.Random(1_000_000, seed: 99);
        var compressed = CodecAssert.Compress(codec, data);
        Assert.True(compressed.Length <= ((IBlockCodec)codec).GetMaxCompressedLength(data.Length));
        Assert.True(compressed.Length < data.Length + (data.Length / 1000) + 16, $"{codecName}: {compressed.Length}");
    }

    [Theory]
    [InlineData("lzss")]
    [InlineData("deflate")]
    public void Repeats_farther_apart_than_blocks_round_trip(string codecName)
    {
        Assert.True(CodecRegistry.TryGet(codecName, out var codec));

        // 3 MB: a 700 KB random segment repeated, so matches cross block and (for deflate) window limits.
        var seg = TestData.Random(700_000, seed: 4);
        var data = seg.Concat(TestData.Text(100_000)).Concat(seg).Concat(seg).Concat(new byte[500_000]).ToArray();
        foreach (var level in new[] { 1, 5, 9 })
        {
            var compressed = CodecAssert.RoundTrips(codec, data, CompressionOptions.Default with { Level = level });
            if (codecName == "lzss" && level >= 5)
                Assert.True(compressed.Length < data.Length / 2, "LZSS with a 1+ MiB window should find the repeats");
        }
    }

    [Property(MaxTest = 150, Replay = "(4242,1717)")]
    public bool Deflate_round_trips_arbitrary_bytes(byte[] data) => RoundTripOk(DeflateCodec.Instance, data);

    [Property(MaxTest = 150, Replay = "(4243,1719)")]
    public bool Lzss_round_trips_arbitrary_bytes(byte[] data) => RoundTripOk(LzssCodec.Instance, data);

    [Property(MaxTest = 150, Replay = "(4244,1721)")]
    public bool Huffman_and_rle_round_trip_arbitrary_bytes(byte[] data) =>
        RoundTripOk(HuffmanCodec.Instance, data) && RoundTripOk(RleCodec.Instance, data);

    [Fact]
    public void Lzss_memory_budget_shrinks_the_window()
    {
        var small = CompressionOptions.Default with { Level = 9, MemoryBudgetBytes = 4 * 1024 * 1024 };
        var data = TestData.Text(300_000);
        var compressed = CodecAssert.Compress(LzssCodec.Instance, data, small);
        Assert.True(compressed[1] < 23, "window log must drop below the level-9 default to fit 4 MiB");
        Assert.Equal(data, CodecAssert.Decompress(LzssCodec.Instance, compressed));
    }

    [Fact]
    public void Lzss_decoder_refuses_windows_beyond_the_memory_limit()
    {
        var compressed = CodecAssert.Compress(LzssCodec.Instance, TestData.Text(1000), CompressionOptions.Default with { Level = 9 });
        var ex = Assert.Throws<InvalidDataException>(() =>
            CodecAssert.Decompress(LzssCodec.Instance, compressed, new DecompressionLimits { MaxMemoryBytes = 1024 * 1024 }));
        Assert.Equal(DecodeFailure.LimitExceeded, DecodeErrors.GetFailure(ex));
    }

    private static bool RoundTripOk(ICodec codec, byte[] data)
    {
        var compressed = CodecAssert.Compress(codec, data);
        return CodecAssert.Decompress(codec, compressed).AsSpan().SequenceEqual(data);
    }
}
