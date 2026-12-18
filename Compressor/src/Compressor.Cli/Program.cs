using Compressor.Abstractions;
using Compressor.Codecs;

// Phase 0 CLI: raw codec compress/decompress. The .cmpz container, "auto", verify and bench arrive in Phase 5.
if (args.Length == 1 && args[0] is "codecs")
{
    foreach (var c in CodecRegistry.All)
        Console.WriteLine($"{(byte)c.Id,3}  {c.Name}");
    return 0;
}

if (args.Length != 4 || args[0] is not ("compress" or "decompress"))
{
    Console.Error.WriteLine("usage: cmp compress|decompress <codec> <in> <out>");
    Console.Error.WriteLine("       cmp codecs");
    return 2;
}

if (!CodecRegistry.TryGet(args[1], out var codec))
{
    Console.Error.WriteLine($"unknown codec '{args[1]}' (see: cmp codecs)");
    return 2;
}

try
{
    using var input = File.OpenRead(args[2]);
    using var output = File.Create(args[3]);
    if (args[0] == "compress")
        codec.Compress(input, output, CompressionOptions.Default);
    else
        codec.Decompress(input, output, DecompressionLimits.Default);
    return 0;
}
catch (InvalidDataException ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}
