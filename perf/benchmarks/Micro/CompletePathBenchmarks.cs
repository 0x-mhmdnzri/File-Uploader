using System.IO.Hashing;
using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Compressor.Abstractions;
using Compressor.Container;

namespace Micro;

/// <summary>
/// CPU of each step a unique 64 MiB upload goes through after its chunks are on disk, in memory
/// (disk excluded), with the server's default settings (auto codec, level 6, 1 MiB blocks, 1 thread):
///   1. inline dedup signatures   SHA-256 + XXH128 over the parts       (UploadService.CompleteAsync)
///   2. background compression    CmpzWriter.Compress                   (CompressionBackgroundService)
///   3. compression verification  CmpzReader.Decompress + SHA-256 again (same)
/// Data: random (incompressible, like media/archives) and text-like (compressible).
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, warmupCount: 1, iterationCount: 6)]
public class CompletePathBenchmarks
{
    [Params("random", "text")]
    public string Data { get; set; } = "random";

    private const int Size = 64 << 20;
    private byte[] _input = null!;
    private byte[] _compressed = null!;
    private MemoryStream _sink = null!;

    private static readonly CmpzOptions Options = new()
    {
        Codec = "auto",
        Compression = CompressionOptions.Default with { Level = 6, BlockSize = 1 << 20, MaxDegreeOfParallelism = 1 },
    };

    private static readonly DecompressionLimits Limits = new() { MaxOutputBytes = long.MaxValue, MaxMemoryBytes = 64L << 20 };

    [GlobalSetup]
    public void Setup()
    {
        _input = new byte[Size];
        var rng = new Random(42);
        if (Data == "random")
        {
            rng.NextBytes(_input);
        }
        else
        {
            // JSON/log-like text: a small vocabulary with numbers, compresses roughly 4-6x with DEFLATE.
            string[] words = ["\"id\":", "\"status\":", "\"Completed\"", "\"size\":", "\"name\":", "upload", "chunk", "{", "}", ",", " ", "\n"];
            var pos = 0;
            while (pos < Size)
            {
                var w = rng.Next(3) == 0 ? rng.Next(100000).ToString() : words[rng.Next(words.Length)];
                for (var i = 0; i < w.Length && pos < Size; i++) _input[pos++] = (byte)w[i];
            }
        }

        _sink = new MemoryStream(Size + (Size >> 4));
        using var ms = new MemoryStream();
        CmpzWriter.Compress(new MemoryStream(_input, writable: false), ms, Options);
        _compressed = ms.ToArray();
        Console.WriteLine($"// {Data}: {Size} -> {_compressed.Length} bytes ({(double)_compressed.Length / Size:P1})");
    }

    [Benchmark(Description = "1. signatures SHA-256 + XXH128")]
    public int Signatures()
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var xxh = new XxHash128();
        for (var off = 0; off < Size; off += 1 << 20)
        {
            sha.AppendData(_input, off, 1 << 20);
            xxh.Append(_input.AsSpan(off, 1 << 20));
        }
        return sha.GetHashAndReset()[0] + xxh.GetCurrentHash()[0];
    }

    [Benchmark(Description = "2. CmpzWriter.Compress (auto, L6)")]
    public long Compress()
    {
        _sink.SetLength(0);
        CmpzWriter.Compress(new MemoryStream(_input, writable: false), _sink, Options);
        return _sink.Length;
    }

    [Benchmark(Description = "3. verify: Decompress + SHA-256")]
    public long Verify()
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sink = new HashSink(sha);
        return CmpzReader.Decompress(new MemoryStream(_compressed, writable: false), sink, Limits);
    }

    [Benchmark(Description = "3a. Decompress only")]
    public long DecompressOnly() => CmpzReader.Decompress(new MemoryStream(_compressed, writable: false), Stream.Null, Limits);

    private sealed class HashSink(IncrementalHash sha) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => sha.AppendData(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => sha.AppendData(buffer);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
