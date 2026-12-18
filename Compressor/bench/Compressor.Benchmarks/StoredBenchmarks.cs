using BenchmarkDotNet.Attributes;
using Compressor.Abstractions;
using Compressor.Codecs;

namespace Compressor.Benchmarks;

/// <summary>
/// Phase 0 harness check: the stored codec is a memcpy, so this measures the framework floor
/// (stream + pooled-buffer overhead) that every real codec's numbers sit on top of.
/// </summary>
[MemoryDiagnoser]
public class StoredBenchmarks
{
    private byte[] _data = [];
    private byte[] _dst = [];

    [Params(64 * 1024, 4 * 1024 * 1024)]
    public int Size { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _data = new byte[Size];
        new Random(1).NextBytes(_data);
        _dst = new byte[Size];
    }

    [Benchmark]
    public int Block() => StoredCodec.Instance.CompressBlock(_data, _dst, CompressionOptions.Default);

    [Benchmark]
    public long Stream()
    {
        using var input = new MemoryStream(_data, writable: false);
        using var output = new MemoryStream(_dst, writable: true);
        StoredCodec.Instance.Compress(input, output, CompressionOptions.Default);
        return output.Position;
    }
}
