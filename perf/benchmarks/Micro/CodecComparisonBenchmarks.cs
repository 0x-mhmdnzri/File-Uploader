using System.IO.Compression;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Compressor.Abstractions;
using Compressor.Container;

namespace Micro;

/// <summary>
/// Reference points for the background compression cost on compressible data (16 MiB of the same
/// text-like data as CompletePathBenchmarks): the project's codec at level 6 (default) and level 1
/// (LargeFileLevel), against the BCL's zlib (native zlib-ng) at Fastest and Optimal.
/// Output sizes are printed so speed is not compared without ratio.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, warmupCount: 1, iterationCount: 5)]
public class CodecComparisonBenchmarks
{
    private const int Size = 16 << 20;
    private byte[] _input = null!;
    private MemoryStream _sink = null!;

    [GlobalSetup]
    public void Setup()
    {
        _input = new byte[Size];
        var rng = new Random(42);
        string[] words = ["\"id\":", "\"status\":", "\"Completed\"", "\"size\":", "\"name\":", "upload", "chunk", "{", "}", ",", " ", "\n"];
        var pos = 0;
        while (pos < Size)
        {
            var w = rng.Next(3) == 0 ? rng.Next(100000).ToString() : words[rng.Next(words.Length)];
            for (var i = 0; i < w.Length && pos < Size; i++) _input[pos++] = (byte)w[i];
        }
        _sink = new MemoryStream(Size);
        Console.WriteLine($"// cmpz L6 {Cmpz(6)} | cmpz L1 {Cmpz(1)} | zlib Fastest {Zlib(CompressionLevel.Fastest)} | zlib Optimal {Zlib(CompressionLevel.Optimal)} bytes of {Size}");
    }

    private long Cmpz(int level)
    {
        _sink.SetLength(0);
        CmpzWriter.Compress(new MemoryStream(_input, writable: false), _sink, new CmpzOptions
        {
            Codec = "auto",
            Compression = CompressionOptions.Default with { Level = level, BlockSize = 1 << 20, MaxDegreeOfParallelism = 1 },
        });
        return _sink.Length;
    }

    private long Zlib(CompressionLevel level)
    {
        _sink.SetLength(0);
        using (var z = new ZLibStream(_sink, level, leaveOpen: true))
            z.Write(_input);
        return _sink.Length;
    }

    [Benchmark(Baseline = true, Description = "cmpz level 6 (default)")]
    public long CmpzL6() => Cmpz(6);

    [Benchmark(Description = "cmpz level 1")]
    public long CmpzL1() => Cmpz(1);

    [Benchmark(Description = "BCL ZLibStream Fastest")]
    public long ZlibFastest() => Zlib(CompressionLevel.Fastest);

    [Benchmark(Description = "BCL ZLibStream Optimal")]
    public long ZlibOptimal() => Zlib(CompressionLevel.Optimal);
}
