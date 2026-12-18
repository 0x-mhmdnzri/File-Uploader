using System.Diagnostics;
using Compressor.Abstractions;
using Xunit;

namespace Compressor.Tests.Infrastructure;

/// <summary>Assertions shared by every codec's test class.</summary>
public static class CodecAssert
{
    /// <summary>Compresses through the stream API and returns the compressed bytes.</summary>
    public static byte[] Compress(ICodec codec, byte[] data, CompressionOptions? options = null)
    {
        using var output = new MemoryStream();
        codec.Compress(new MemoryStream(data, writable: false), output, options ?? CompressionOptions.Default);
        return output.ToArray();
    }

    /// <summary>Decompresses through the stream API and returns the original bytes.</summary>
    public static byte[] Decompress(ICodec codec, byte[] compressed, DecompressionLimits? limits = null)
    {
        using var output = new MemoryStream();
        codec.Decompress(new MemoryStream(compressed, writable: false), output, limits ?? DecompressionLimits.Default);
        return output.ToArray();
    }

    /// <summary>Asserts Decompress(Compress(x)) == x via the stream API, and via the block API if available.</summary>
    public static byte[] RoundTrips(ICodec codec, byte[] data, CompressionOptions? options = null)
    {
        var compressed = Compress(codec, data, options);
        Assert.Equal(data, Decompress(codec, compressed));

        // Determinism: the same input and options give the same bytes.
        Assert.Equal(compressed, Compress(codec, data, options));

        if (codec is IBlockCodec block)
        {
            var dst = new byte[block.GetMaxCompressedLength(data.Length)];
            var written = block.CompressBlock(data, dst, options ?? CompressionOptions.Default);
            var back = new byte[data.Length];
            var restored = block.DecompressBlock(dst.AsSpan(0, written), back, DecompressionLimits.Default);
            Assert.Equal(data.Length, restored);
            Assert.Equal(data, back);
        }

        return compressed;
    }

    /// <summary>
    /// Asserts that decoding <paramref name="malformed"/> either succeeds or throws
    /// <see cref="InvalidDataException"/>. Any other exception type, or running past
    /// <paramref name="timeout"/>, fails the test.
    /// </summary>
    public static void RejectsOrDecodes(ICodec codec, byte[] malformed, DecompressionLimits? limits = null, TimeSpan? timeout = null)
    {
        var budget = timeout ?? TimeSpan.FromSeconds(5);
        var sw = Stopwatch.StartNew();
        try
        {
            Decompress(codec, malformed, limits ?? new DecompressionLimits { MaxOutputBytes = 16 * 1024 * 1024 });
        }
        catch (InvalidDataException)
        {
            // Expected for corrupt input.
        }

        Assert.True(sw.Elapsed < budget, $"Decoder took {sw.Elapsed} on malformed input (budget {budget}).");
    }
}
