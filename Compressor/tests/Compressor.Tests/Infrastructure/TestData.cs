using System.Text;

namespace Compressor.Tests.Infrastructure;

/// <summary>
/// The round-trip corpus every codec must pass. All random data uses fixed seeds, so a failure always
/// reproduces with the same bytes.
/// </summary>
public static class TestData
{
    /// <summary>Named inputs: (name, bytes). Names show up in test output.</summary>
    public static IEnumerable<(string Name, byte[] Data)> Corpus()
    {
        yield return ("empty", []);
        yield return ("one-byte", [0x42]);
        for (var b = 0; b < 256; b += 51)
            yield return ($"single-{b}", [(byte)b]);
        yield return ("all-256-values", Enumerable.Range(0, 256).Select(i => (byte)i).ToArray());
        yield return ("zeros-64k", new byte[64 * 1024]);
        yield return ("random-64k", Random(64 * 1024, seed: 1));
        foreach (var period in new[] { 1, 2, 3, 7, 64, 255, 1000 })
            yield return ($"period-{period}", Periodic(32 * 1024, period, seed: period));
        yield return ("text", Text(48 * 1024));
        yield return ("json", Json(400));
        yield return ("mixed", [.. Text(8 * 1024), .. Random(8 * 1024, seed: 2), .. new byte[8 * 1024], .. Json(40)]);
    }

    /// <summary>xUnit member data for <see cref="Corpus"/>.</summary>
    public static IEnumerable<object[]> CorpusNames()
    {
        foreach (var (name, _) in Corpus())
            yield return [name];
    }

    /// <summary>Looks up a corpus entry by name.</summary>
    public static byte[] Get(string name) => Corpus().First(x => x.Name == name).Data;

    /// <summary>Uniform random bytes from a fixed seed.</summary>
    public static byte[] Random(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    /// <summary>A random pattern of <paramref name="period"/> bytes repeated to <paramref name="length"/>.</summary>
    public static byte[] Periodic(int length, int period, int seed)
    {
        var pattern = Random(period, seed);
        var data = new byte[length];
        for (var i = 0; i < length; i++)
            data[i] = pattern[i % period];
        return data;
    }

    /// <summary>English-like text built from a fixed word list and seed.</summary>
    public static byte[] Text(int length)
    {
        string[] words =
        [
            "the", "quick", "brown", "fox", "jumps", "over", "lazy", "dog", "compression", "entropy",
            "model", "upload", "file", "server", "chunk", "stream", "window", "match", "literal", "and",
        ];
        var rng = new Random(7);
        var sb = new StringBuilder(length + 16);
        while (sb.Length < length)
        {
            sb.Append(words[rng.Next(words.Length)]);
            sb.Append(rng.Next(12) == 0 ? ".\n" : " ");
        }

        return Encoding.ASCII.GetBytes(sb.ToString(0, length));
    }

    /// <summary>JSON records like an API log.</summary>
    public static byte[] Json(int records)
    {
        var rng = new Random(11);
        var sb = new StringBuilder();
        sb.Append('[');
        for (var i = 0; i < records; i++)
        {
            if (i > 0) sb.Append(",\n");
            sb.Append("{\"id\":").Append(i)
              .Append(",\"status\":\"").Append(rng.Next(3) switch { 0 => "Pending", 1 => "Completed", _ => "Failed" })
              .Append("\",\"size\":").Append(rng.Next(1, 1 << 30))
              .Append(",\"name\":\"file-").Append(rng.Next(10000)).Append(".bin\"}");
        }

        sb.Append(']');
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
