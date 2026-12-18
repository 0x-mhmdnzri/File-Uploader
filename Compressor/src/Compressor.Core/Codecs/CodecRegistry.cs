using Compressor.Abstractions;

namespace Compressor.Codecs;

/// <summary>Maps <see cref="CodecId"/> values and names to codec instances.</summary>
public static class CodecRegistry
{
    // Indexed by CodecId: allocation-free lookup with no dependence on hash ordering.
    private static readonly ICodec?[] Codecs = Build();

    /// <summary>All registered codecs, in <see cref="CodecId"/> order.</summary>
    public static IReadOnlyList<ICodec> All { get; } = Array.FindAll(Codecs, c => c is not null)!;

    /// <summary>Returns the codec for <paramref name="id"/>.</summary>
    /// <exception cref="InvalidDataException">The id is unknown (e.g. read from a damaged header).</exception>
    public static ICodec Get(CodecId id)
    {
        var index = (int)id;
        return index < Codecs.Length && Codecs[index] is { } codec
            ? codec
            : throw DecodeErrors.Corrupt($"Unknown or unsupported codec id {index}.");
    }

    /// <summary>Finds a codec by its <see cref="ICodec.Name"/> (case-insensitive).</summary>
    public static bool TryGet(string name, out ICodec codec)
    {
        foreach (var c in All)
        {
            if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                codec = c;
                return true;
            }
        }

        codec = null!;
        return false;
    }

    private static ICodec?[] Build()
    {
        var codecs = new ICodec?[(int)CodecId.ContextMixing + 1];
        codecs[(int)CodecId.Stored] = StoredCodec.Instance;
        codecs[(int)CodecId.Rle] = RleCodec.Instance;
        codecs[(int)CodecId.Huffman] = HuffmanCodec.Instance;
        codecs[(int)CodecId.Lzss] = LzssCodec.Instance;
        codecs[(int)CodecId.Deflate] = Deflate.DeflateCodec.Instance;
        return codecs;
    }
}
