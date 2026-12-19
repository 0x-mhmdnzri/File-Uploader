using System.Globalization;
using Compressor.Abstractions;
using Compressor.Codecs;
using Compressor.Container;

// cmp codecs | compress/decompress (raw codec stream) | pack/unpack (.cmpz container)
if (args.Length == 1 && args[0] is "codecs")
{
    foreach (var c in CodecRegistry.All)
        Console.WriteLine($"{(byte)c.Id,3}  {c.Name}");
    return 0;
}

try
{
    switch (args)
    {
        case ["compress" or "decompress", var name, var input, var output]:
            if (!CodecRegistry.TryGet(name, out var codec))
            {
                Console.Error.WriteLine($"unknown codec '{name}' (see: cmp codecs)");
                return 2;
            }

            using (var i = File.OpenRead(input))
            using (var o = File.Create(output))
            {
                if (args[0] == "compress")
                    codec.Compress(i, o, CompressionOptions.Default);
                else
                    codec.Decompress(i, o, DecompressionLimits.Default);
            }

            return 0;

        case ["pack", var input, var output, .. var rest]:
            var options = new CmpzOptions();
            var level = CompressionOptions.Default.Level;
            for (var k = 0; k + 1 < rest.Length; k += 2)
            {
                switch (rest[k])
                {
                    case "--codec": options = options with { Codec = rest[k + 1] }; break;
                    case "--level": level = int.Parse(rest[k + 1], CultureInfo.InvariantCulture); break;
                    default: return Usage();
                }
            }

            options = options with { Compression = CompressionOptions.Default with { Level = level } };
            using (var i = File.OpenRead(input))
            using (var o = File.Create(output))
            {
                var s = CmpzWriter.Compress(i, o, options);
                Console.WriteLine(FormattableString.Invariant(
                    $"{s.OriginalLength} -> {s.CompressedLength} bytes, {s.Blocks} blocks ({s.StoredBlocks} stored)"));
            }

            return 0;

        case ["unpack", var input, var output]:
            using (var i = File.OpenRead(input))
            using (var o = File.Create(output))
                CmpzReader.Decompress(i, o, DecompressionLimits.Default with { MaxOutputBytes = long.MaxValue });
            return 0;

        default:
            return Usage();
    }
}
catch (InvalidDataException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

static int Usage()
{
    Console.Error.WriteLine("usage: cmp codecs");
    Console.Error.WriteLine("       cmp compress|decompress <codec> <in> <out>      raw codec stream");
    Console.Error.WriteLine("       cmp pack <in> <out.cmpz> [--codec auto|<name>] [--level 1-9]");
    Console.Error.WriteLine("       cmp unpack <in.cmpz> <out>");
    return 2;
}
