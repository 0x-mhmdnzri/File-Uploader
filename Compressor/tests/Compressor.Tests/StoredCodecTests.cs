using Compressor.Abstractions;
using Compressor.Codecs;
using Compressor.Tests.Infrastructure;
using FsCheck.Xunit;
using Xunit;

namespace Compressor.Tests;

public class StoredCodecTests
{
    private static readonly StoredCodec Codec = StoredCodec.Instance;

    [Theory]
    [MemberData(nameof(TestData.CorpusNames), MemberType = typeof(TestData))]
    public void RoundTrips_corpus(string name)
    {
        var data = TestData.Get(name);
        var compressed = CodecAssert.RoundTrips(Codec, data);
        Assert.Equal(data.Length, compressed.Length);
    }

    [Property(MaxTest = 200, Replay = "(12345,67890)")]
    public bool RoundTrips_random_input(byte[] data)
    {
        return CodecAssert.Decompress(Codec, CodecAssert.Compress(Codec, data)).AsSpan().SequenceEqual(data);
    }

    [Fact]
    public void Decompress_enforces_MaxOutputBytes()
    {
        var data = TestData.Random(100_000, seed: 3);
        var ex = Assert.Throws<InvalidDataException>(() =>
            CodecAssert.Decompress(Codec, data, new DecompressionLimits { MaxOutputBytes = 99_999 }));
        Assert.Equal(DecodeFailure.LimitExceeded, DecodeErrors.GetFailure(ex));
    }

    [Fact]
    public void DecompressBlock_rejects_output_larger_than_destination()
    {
        var src = new byte[10];
        var ex = Assert.Throws<InvalidDataException>(() =>
            Codec.DecompressBlock(src, new byte[9], DecompressionLimits.Default));
        Assert.Equal(DecodeFailure.Corrupt, DecodeErrors.GetFailure(ex));
    }

    [Fact]
    public void CompressBlock_rejects_small_destination()
    {
        Assert.Throws<ArgumentException>(() =>
            Codec.CompressBlock(new byte[10], new byte[9], CompressionOptions.Default));
    }

    [Fact]
    public void Registry_resolves_by_id_and_name()
    {
        Assert.Same(Codec, CodecRegistry.Get(CodecId.Stored));
        Assert.True(CodecRegistry.TryGet("STORED", out var byName));
        Assert.Same(Codec, byName);
    }

    [Fact]
    public void Registry_rejects_unknown_id_as_corrupt_data()
    {
        Assert.Throws<InvalidDataException>(() => { _ = CodecRegistry.Get((CodecId)200); });
    }
}
