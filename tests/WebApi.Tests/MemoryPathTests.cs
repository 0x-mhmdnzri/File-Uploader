using System.Buffers.Binary;
using System.Security.Cryptography;
using WebApi.Domain;
using WebApi.Hashing;
using WebApi.Infrastructure;
using WebApi.Services;
using WebApi.Storages;
using Xunit;
using TestOptions = Microsoft.Extensions.Options.Options;

namespace WebApi.Tests;

public sealed class MemoryPathTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"uploader-mem-{Guid.NewGuid():N}");

    public MemoryPathTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    // Reference definition: SHA-256( LE64(size) || head || tail ), hashed over one concatenated buffer.
    private static string ReferenceFingerprint(byte[] data, int n)
    {
        var head = data.Length <= 2L * n ? data : data[..n];
        var tail = data.Length <= 2L * n ? [] : data[^n..];
        var all = new byte[8 + head.Length + tail.Length];
        BinaryPrimitives.WriteInt64LittleEndian(all, data.Length);
        head.CopyTo(all, 8);
        tail.CopyTo(all, 8 + head.Length);
        return Convert.ToHexStringLower(SHA256.HashData(all));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4096)]          // whole file hashed (size <= 2N)
    [InlineData(8192)]          // exactly 2N
    [InlineData(8193)]          // head + tail
    [InlineData(1_000_000)]     // head + tail, several pooled-buffer reads per sample
    public async Task FileFingerprintMatchesConcatenatedDefinition(int size)
    {
        const int n = 4096;
        var data = new byte[size];
        Random.Shared.NextBytes(data);
        var path = Path.Combine(_root, $"f{size}");
        await File.WriteAllBytesAsync(path, data);

        var expected = ReferenceFingerprint(data, n);
        Assert.Equal(expected, await ContentFingerprint.ComputeFromFileAsync(path, size, n));

        var head = size <= 2 * n ? data : data[..n];
        var tail = size <= 2 * n ? Array.Empty<byte>() : data[^n..];
        Assert.Equal(expected, ContentFingerprint.ComputeFromSamples(size, head, tail));
    }

    [Theory]
    [InlineData("0A0B0C0D", true)]
    [InlineData("0a0b0c0d", true)]
    [InlineData("0a0b0c0e", false)]
    [InlineData("0a0b0c", false)]
    [InlineData("zz0b0c0d", false)]
    [InlineData("", false)]
    public void HexEqualsComparesWithoutCase(string hex, bool equal) =>
        Assert.Equal(equal, ChunkCrc32.HexEquals(hex, [0x0a, 0x0b, 0x0c, 0x0d]));

    [Theory]
    [InlineData("  0x0a0b0c0d ", "0x", "0a0b0c0d")]
    [InlineData("SHA256:abcd", "sha256:", "abcd")]
    [InlineData("abcd", "sha256:", "abcd")]
    [InlineData(null, "0x", "")]
    public void TrimPrefixMatchesOldNormalization(string? value, string prefix, string expected) =>
        Assert.Equal(expected, ChunkCrc32.TrimPrefix(value, prefix).ToString(), ignoreCase: true);

    [Fact]
    public async Task SessionCacheSweepsEntriesThatAreNeverReadAgain()
    {
        var cache = new SessionCache(TimeSpan.FromMilliseconds(50));
        for (var i = 0; i < 100; i++)
            cache.Set(new UploadSession { Id = Guid.NewGuid() });
        Assert.Equal(100, cache.Count);

        await Task.Delay(120);
        var live = new UploadSession { Id = Guid.NewGuid() };
        cache.Set(live); // triggers the due sweep

        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGet(live.Id, out _));
    }

    [Fact]
    public async Task ChunkPublishedFromSmallReadsKeepsBytesAndRejectsOversize()
    {
        using var storage = new FileSystemStorage(TestOptions.Create(new StorageOptions
        {
            TempPath = Path.Combine(_root, "parts"),
            FinalPath = Path.Combine(_root, "final")
        }), new Sha256FileHasher());
        var id = Guid.NewGuid();
        await storage.EnsureSessionDirectoriesAsync(id);

        var data = new byte[3 * 1024 * 1024 + 17];
        Random.Shared.NextBytes(data);
        Assert.True(await storage.PublishChunkAsync(id, 0, new TrickleStream(data), data.Length, () => { }, default));
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(_root, "parts", id.ToString("N"), "part", "0")));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            storage.PublishChunkAsync(id, 1, new TrickleStream(data), data.Length - 1, () => { }, default));
        Assert.False(await storage.ChunkExistsAsync(id, 1));
    }

    // Hands out at most 7 KiB per read, like a network body.
    private sealed class TrickleStream(byte[] data) : Stream
    {
        private int _pos;
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var n = Math.Min(Math.Min(buffer.Length, 7 * 1024), data.Length - _pos);
            data.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            ValueTask.FromResult(Read(buffer.Span));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
