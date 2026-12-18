using Compressor.Abstractions;
using Compressor.Container;
using Compressor.Tests.Infrastructure;
using Xunit;

namespace Compressor.Tests;

public class ContainerTests
{
    private static readonly CompressionOptions SmallBlocks = CompressionOptions.Default with { BlockSize = 16 * 1024 };

    public static IEnumerable<object[]> CodecsAndCorpus()
    {
        foreach (var codec in new[] { "auto", "stored", "deflate", "lzss", "huffman", "rle" })
        {
            foreach (var (name, _) in TestData.Corpus())
                yield return [codec, name];
        }
    }

    [Theory]
    [MemberData(nameof(CodecsAndCorpus))]
    public void Round_trips_sequentially_and_randomly(string codec, string input)
    {
        var data = TestData.Get(input);
        var bytes = Write(data, new CmpzOptions { Codec = codec, Compression = SmallBlocks });

        var back = new MemoryStream();
        Assert.Equal(data.Length, CmpzReader.Decompress(new MemoryStream(bytes), back, DecompressionLimits.Default));
        Assert.Equal(data, back.ToArray());

        using var s = CmpzReadStream.Open(new MemoryStream(bytes), DecompressionLimits.Default);
        Assert.Equal(data.Length, s.Length);
        var all = new MemoryStream();
        s.CopyTo(all);
        Assert.Equal(data, all.ToArray());
    }

    [Fact]
    public void Random_access_reads_match_the_original()
    {
        var data = TestData.Get("mixed").Concat(TestData.Text(200_000)).Concat(TestData.Random(50_000, 8)).ToArray();
        var bytes = Write(data, new CmpzOptions { Compression = SmallBlocks });
        using var s = CmpzReadStream.Open(new MemoryStream(bytes), DecompressionLimits.Default);
        var rng = new Random(17);
        for (var i = 0; i < 500; i++)
        {
            var start = rng.Next(data.Length);
            var len = rng.Next(1, 70_000);
            s.Position = start;
            var buf = new byte[len];
            var got = s.ReadAtLeast(buf, len, throwOnEndOfStream: false);
            Assert.Equal(Math.Min(len, data.Length - start), got);
            Assert.True(buf.AsSpan(0, got).SequenceEqual(data.AsSpan(start, got)));
        }

        s.Position = data.Length + 10;
        Assert.Equal(0, s.Read(new byte[10]));
    }

    [Fact]
    public async Task Async_reads_match_sync_reads()
    {
        var data = TestData.Text(300_000);
        var bytes = Write(data, new CmpzOptions { Compression = SmallBlocks });
        await using var s = CmpzReadStream.Open(new MemoryStream(bytes), DecompressionLimits.Default);
        s.Position = 12_345;
        var buf = new byte[100_000];
        var got = await s.ReadAtLeastAsync(buf, buf.Length, throwOnEndOfStream: false);
        Assert.Equal(buf.Length, got);
        Assert.True(buf.AsSpan().SequenceEqual(data.AsSpan(12_345, buf.Length)));
    }

    [Fact]
    public void Auto_mode_stores_incompressible_and_compresses_text()
    {
        var random = TestData.Random(200_000, 3);
        var rnd = Summary(random, new CmpzOptions { Compression = SmallBlocks });
        Assert.Equal(rnd.Blocks, rnd.StoredBlocks);
        Assert.True(rnd.CompressedLength < random.Length + 1024, "stored fallback overhead stays tiny");

        var text = TestData.Text(200_000);
        var txt = Summary(text, new CmpzOptions { Compression = SmallBlocks });
        Assert.Equal(0, txt.StoredBlocks);
        Assert.True(txt.CompressedLength < text.Length / 2);
    }

    [Fact]
    public void Auto_mode_skips_known_compressed_formats()
    {
        // A "JPEG" whose body would compress: the signature alone makes auto mode store it.
        var fake = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }.Concat(new byte[100_000]).ToArray();
        var s = Summary(fake, new CmpzOptions { Compression = SmallBlocks });
        Assert.Equal(s.Blocks, s.StoredBlocks);
        var forced = Summary(fake, new CmpzOptions { Codec = "deflate", Compression = SmallBlocks });
        Assert.Equal(0, forced.StoredBlocks);
    }

    [Fact]
    public void Parallel_compression_is_byte_identical_to_sequential()
    {
        var data = TestData.Get("mixed").Concat(TestData.Text(500_000)).ToArray();
        var seq = Write(data, new CmpzOptions { Compression = SmallBlocks });
        var par = Write(data, new CmpzOptions { Compression = SmallBlocks with { MaxDegreeOfParallelism = 4 } });
        Assert.Equal(seq, par);
    }

    [Fact]
    public void Empty_input_round_trips()
    {
        var bytes = Write([], new CmpzOptions());
        Assert.True(CmpzFormat.HasHeader(bytes));
        var back = new MemoryStream();
        Assert.Equal(0, CmpzReader.Decompress(new MemoryStream(bytes), back, DecompressionLimits.Default));
        using var s = CmpzReadStream.Open(new MemoryStream(bytes), DecompressionLimits.Default);
        Assert.Equal(0, s.Length);
    }

    [Fact]
    public void Limits_are_enforced_before_decoding()
    {
        var bytes = Write(TestData.Text(100_000), new CmpzOptions { Compression = SmallBlocks });
        var ex = Assert.Throws<InvalidDataException>(() =>
            CmpzReadStream.Open(new MemoryStream(bytes), new DecompressionLimits { MaxOutputBytes = 99_999 }));
        Assert.Equal(DecodeFailure.LimitExceeded, DecodeErrors.GetFailure(ex));
        ex = Assert.Throws<InvalidDataException>(() =>
            CmpzReader.Decompress(new MemoryStream(bytes), Stream.Null, new DecompressionLimits { MaxOutputBytes = 99_999 }));
        Assert.Equal(DecodeFailure.LimitExceeded, DecodeErrors.GetFailure(ex));
    }

    [Fact]
    public void Entropy_estimate_is_sane()
    {
        Assert.Equal(0, ContentSniffer.EntropyQ16(new byte[1000]));
        var random = ContentSniffer.EntropyQ16(TestData.Random(1 << 20, 1)) / 65536.0;
        Assert.InRange(random, 7.99, 8.0);
        var text = ContentSniffer.EntropyQ16(TestData.Text(100_000)) / 65536.0;
        Assert.InRange(text, 3.0, 5.0);
        Assert.Equal(10L << 16, ContentSniffer.Log2Q16(1024));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void Streams_more_than_2GB_with_bounded_memory()
    {
        // 2.5 GB of generated data through writer → reader without holding it in memory.
        const long size = 2_500_000_000L;
        var tmp = Path.GetTempFileName();
        try
        {
            using (var f = File.Create(tmp))
                CmpzWriter.Compress(new PatternStream(size), f, new CmpzOptions());
            using var r = File.OpenRead(tmp);
            var check = new VerifyingSink();
            Assert.Equal(size, CmpzReader.Decompress(r, check, DecompressionLimits.Default));
            Assert.Equal(size, check.Count);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    private static byte[] Write(byte[] data, CmpzOptions options)
    {
        var output = new MemoryStream();
        CmpzWriter.Compress(new MemoryStream(data), output, options);
        return output.ToArray();
    }

    private static CmpzSummary Summary(byte[] data, CmpzOptions options) =>
        CmpzWriter.Compress(new MemoryStream(data), Stream.Null, options);

    /// <summary>Byte i = (i * 31 + i / 4096) mod 251: compressible but never all-equal.</summary>
    private sealed class PatternStream(long length) : Stream
    {
        private long _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - _pos);
            for (var i = 0; i < n; i++)
                buffer[offset + i] = Expected(_pos + i);
            _pos += n;
            return n;
        }

        public static byte Expected(long i) => (byte)(((i * 31) + (i / 4096)) % 251);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class VerifyingSink : Stream
    {
        public long Count { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => Count;
        public override long Position { get => Count; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            foreach (var b in buffer)
            {
                if (b != PatternStream.Expected(Count))
                    throw new InvalidOperationException($"Mismatch at {Count}");
                Count++;
            }
        }
    }
}
