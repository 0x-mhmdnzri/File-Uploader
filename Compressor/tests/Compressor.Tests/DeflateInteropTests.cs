using System.IO.Compression;
using Compressor.Abstractions;
using Compressor.Codecs.Deflate;
using Compressor.Tests.Infrastructure;
using Xunit;

namespace Compressor.Tests;

/// <summary>Our DEFLATE must interoperate with System.IO.Compression (zlib-ng/zlib) in both directions.</summary>
public class DeflateInteropTests
{
    public static IEnumerable<object[]> CorpusAndLevels()
    {
        foreach (var (name, _) in TestData.Corpus())
        {
            foreach (var level in new[] { 1, 4, 6, 9 })
                yield return [name, level];
        }
    }

    public static IEnumerable<object[]> CorpusAndSystemLevels()
    {
        foreach (var (name, _) in TestData.Corpus())
        {
            foreach (var level in new[] { CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.Optimal, CompressionLevel.SmallestSize })
                yield return [name, level];
        }
    }

    [Theory]
    [MemberData(nameof(CorpusAndLevels))]
    public void Our_deflate_decodes_with_DeflateStream(string input, int level)
    {
        var data = TestData.Get(input);
        var ours = CodecAssert.Compress(DeflateCodec.Instance, data, CompressionOptions.Default with { Level = level });
        using var ds = new DeflateStream(new MemoryStream(ours), CompressionMode.Decompress);
        using var back = new MemoryStream();
        ds.CopyTo(back);
        Assert.Equal(data, back.ToArray());
    }

    [Theory]
    [MemberData(nameof(CorpusAndSystemLevels))]
    public void DeflateStream_output_decodes_with_ours(string input, CompressionLevel level)
    {
        var data = TestData.Get(input);
        var theirs = new MemoryStream();
        using (var ds = new DeflateStream(theirs, level, leaveOpen: true))
            ds.Write(data);
        if (SystemWroteNothing(data, theirs))
            return;
        Assert.Equal(data, CodecAssert.Decompress(DeflateCodec.Instance, theirs.ToArray()));
    }

    [Theory]
    [MemberData(nameof(CorpusAndLevels))]
    public void Our_gzip_and_zlib_decode_with_System_streams(string input, int level)
    {
        var data = TestData.Get(input);
        var options = CompressionOptions.Default with { Level = level };

        var gz = new MemoryStream();
        GzipFormat.Compress(new MemoryStream(data), gz, options);
        using (var s = new GZipStream(new MemoryStream(gz.ToArray()), CompressionMode.Decompress))
        {
            var back = new MemoryStream();
            s.CopyTo(back);
            Assert.Equal(data, back.ToArray());
        }

        var zl = new MemoryStream();
        ZlibFormat.Compress(new MemoryStream(data), zl, options);
        using (var s = new ZLibStream(new MemoryStream(zl.ToArray()), CompressionMode.Decompress))
        {
            var back = new MemoryStream();
            s.CopyTo(back);
            Assert.Equal(data, back.ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(CorpusAndSystemLevels))]
    public void System_gzip_and_zlib_decode_with_ours(string input, CompressionLevel level)
    {
        var data = TestData.Get(input);

        var gz = new MemoryStream();
        using (var s = new GZipStream(gz, level, leaveOpen: true))
            s.Write(data);
        if (SystemWroteNothing(data, gz))
            return;
        var back = new MemoryStream();
        GzipFormat.Decompress(new MemoryStream(gz.ToArray()), back, DecompressionLimits.Default);
        Assert.Equal(data, back.ToArray());

        var zl = new MemoryStream();
        using (var s = new ZLibStream(zl, level, leaveOpen: true))
            s.Write(data);
        back = new MemoryStream();
        ZlibFormat.Decompress(new MemoryStream(zl.ToArray()), back, DecompressionLimits.Default);
        Assert.Equal(data, back.ToArray());
    }

    /// <summary>
    /// .NET's DeflateStream/GZipStream write zero bytes for empty input. That is not a valid DEFLATE
    /// stream (RFC 1951 requires a final block), so our decoder rightly rejects it; we check only that
    /// this is the case and that our own encoder emits a proper empty stream instead.
    /// </summary>
    private static bool SystemWroteNothing(byte[] data, MemoryStream output)
    {
        if (data.Length != 0 || output.Length != 0)
            return false;
        Assert.Throws<InvalidDataException>(() => CodecAssert.Decompress(DeflateCodec.Instance, []));
        Assert.Equal(new byte[] { 0x03, 0x00 }, CodecAssert.Compress(DeflateCodec.Instance, []));
        return true;
    }

    [Fact]
    public void Concatenated_gzip_members_decode_as_one()
    {
        var a = TestData.Text(5000);
        var b = TestData.Json(30);
        var gz = new MemoryStream();
        GzipFormat.Compress(new MemoryStream(a), gz, CompressionOptions.Default);
        GzipFormat.Compress(new MemoryStream(b), gz, CompressionOptions.Default);
        var back = new MemoryStream();
        GzipFormat.Decompress(new MemoryStream(gz.ToArray()), back, DecompressionLimits.Default);
        Assert.Equal(a.Concat(b).ToArray(), back.ToArray());
    }

    [Fact]
    public void Our_ratio_is_reported_against_DeflateStream_SmallestSize()
    {
        // Not a pass/fail ratio claim: guards against a gross regression (more than 10% worse on text).
        var data = TestData.Text(256 * 1024);
        var ours = CodecAssert.Compress(DeflateCodec.Instance, data, CompressionOptions.Default with { Level = 9 }).Length;
        var theirs = new MemoryStream();
        using (var ds = new DeflateStream(theirs, CompressionLevel.SmallestSize, leaveOpen: true))
            ds.Write(data);
        Assert.True(ours <= theirs.Length * 1.10, $"ours={ours} DeflateStream={theirs.Length}");
    }
}
