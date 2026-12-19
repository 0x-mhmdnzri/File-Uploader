using System.Diagnostics;
using System.IO.Compression;
using Compressor.Abstractions;
using Compressor.Codecs;
using Compressor.Container;

namespace Compressor.Benchmarks;

/// <summary>
/// <c>-- table &lt;file&gt;...</c>: compressed size, ratio and median throughput of every codec and of the
/// .NET baselines on each file, printed as the Markdown table used in docs/RESULTS.md.
/// Each cell is the median of <see cref="Runs"/> timed runs after one warm-up run; min and max are
/// printed next to it so the spread is visible. Allocation and peak working set are measured by the
/// BenchmarkDotNet classes, not here.
/// </summary>
internal static class RatioTable
{
    private const int Runs = 5;

    private sealed record Entry(string Codec, int Level, Func<byte[], byte[]> Compress, Func<byte[], int, byte[]> Decompress);

    public static int Run(string[] files)
    {
        Console.WriteLine($"Runs per cell: {Runs} (median, [min–max]) after 1 warm-up · {Environment.ProcessorCount} logical CPUs · {Environment.OSVersion} · .NET {Environment.Version}");
        Console.WriteLine();
        Console.WriteLine("| File | Codec | Level | Size | Ratio | bpb | Comp MB/s | Decomp MB/s |");
        Console.WriteLine("|------|-------|-------|------|-------|-----|-----------|-------------|");
        foreach (var file in files)
        {
            var data = File.ReadAllBytes(file);
            foreach (var e in Entries())
                Measure(Path.GetFileName(file), data, e);
        }

        return 0;
    }

    private static IEnumerable<Entry> Entries()
    {
        foreach (var name in new[] { "rle", "huffman" })
            yield return Codec(name, 6);
        foreach (var level in new[] { 1, 6, 9 })
            yield return Codec("lzss", level);
        foreach (var level in new[] { 1, 6, 9 })
            yield return Codec("deflate", level);
        yield return new Entry("cmpz auto", 6,
            d => { using var o = new MemoryStream(); CmpzWriter.Compress(new MemoryStream(d), o, new CmpzOptions()); return o.ToArray(); },
            (c, n) => { using var o = new MemoryStream(n); CmpzReader.Decompress(new MemoryStream(c), o, DecompressionLimits.Default); return o.ToArray(); });
        yield return Baseline("System DeflateStream", CompressionLevel.Optimal,
            s => new DeflateStream(s, CompressionLevel.Optimal, true), s => new DeflateStream(s, CompressionMode.Decompress));
        yield return Baseline("System DeflateStream", CompressionLevel.SmallestSize,
            s => new DeflateStream(s, CompressionLevel.SmallestSize, true), s => new DeflateStream(s, CompressionMode.Decompress));
        yield return Baseline("System Brotli", CompressionLevel.SmallestSize,
            s => new BrotliStream(s, CompressionLevel.SmallestSize, true), s => new BrotliStream(s, CompressionMode.Decompress));
    }

    private static Entry Codec(string name, int level)
    {
        CodecRegistry.TryGet(name, out var codec);
        var options = CompressionOptions.Default with { Level = level };
        return new Entry(name, level,
            d => { using var o = new MemoryStream(); codec!.Compress(new MemoryStream(d), o, options); return o.ToArray(); },
            (c, n) => { using var o = new MemoryStream(n); codec!.Decompress(new MemoryStream(c), o, DecompressionLimits.Default); return o.ToArray(); });
    }

    private static Entry Baseline(string name, CompressionLevel level, Func<Stream, Stream> enc, Func<Stream, Stream> dec) =>
        new(name, level == CompressionLevel.SmallestSize ? 11 : 0,
            d =>
            {
                using var o = new MemoryStream();
                using (var s = enc(o))
                    s.Write(d);
                return o.ToArray();
            },
            (c, n) =>
            {
                using var o = new MemoryStream(n);
                using (var s = dec(new MemoryStream(c)))
                    s.CopyTo(o);
                return o.ToArray();
            });

    private static void Measure(string file, byte[] data, Entry e)
    {
        var packed = e.Compress(data);
        if (!e.Decompress(packed, data.Length).AsSpan().SequenceEqual(data))
            throw new InvalidOperationException($"{e.Codec} did not round-trip {file}.");

        var comp = Time(() => e.Compress(data));
        var decomp = Time(() => e.Decompress(packed, data.Length));
        var mb = data.Length / 1e6;
        var level = e.Codec.StartsWith("System", StringComparison.Ordinal) ? (e.Level == 11 ? "Smallest" : "Optimal") : e.Level.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var ratio = packed.Length == 0 ? 0 : (double)data.Length / packed.Length;
        var bpb = data.Length == 0 ? 0 : 8.0 * packed.Length / data.Length;
        Console.WriteLine(FormattableString.Invariant(
            $"| {file} | {e.Codec} | {level} | {packed.Length:N0} | {ratio:F3} | {bpb:F3} | {Rate(mb, comp)} | {Rate(mb, decomp)} |"));
    }

    private static string Rate(double mb, double[] seconds) =>
        FormattableString.Invariant($"{mb / seconds[Runs / 2]:F1} [{mb / seconds[^1]:F1}–{mb / seconds[0]:F1}]");

    private static double[] Time(Action action)
    {
        action();
        var t = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var sw = Stopwatch.StartNew();
            action();
            t[i] = sw.Elapsed.TotalSeconds;
        }

        Array.Sort(t);
        return t;
    }
}
