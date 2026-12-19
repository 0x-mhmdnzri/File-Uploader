using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;

namespace Micro;

/// <summary>
/// CPU cost of hashing on this machine (no SHA-NI on Ivy Bridge): the complete path hashes
/// every merged byte with SHA-256. Measured per 32 MiB, in memory, so disk is excluded.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Throughput, warmupCount: 2, iterationCount: 8)]
public class HashBenchmarks
{
    private byte[] _data = null!;

    [GlobalSetup]
    public void Setup()
    {
        _data = new byte[32 << 20];
        new Random(42).NextBytes(_data);
    }

    [Benchmark(Baseline = true, Description = "SHA-256 32 MiB")]
    public byte[] Sha256() => SHA256.HashData(_data);

    [Benchmark(Description = "CRC32 32 MiB (System.IO.Hashing)")]
    public uint Crc32() => System.IO.Hashing.Crc32.HashToUInt32(_data);

    [Benchmark(Description = "XxHash3 32 MiB (System.IO.Hashing)")]
    public ulong XxHash3() => System.IO.Hashing.XxHash3.HashToUInt64(_data);
}
