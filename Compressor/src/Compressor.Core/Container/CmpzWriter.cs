using System.Buffers;
using Compressor.Abstractions;
using Compressor.Codecs;
using Compressor.IO;

namespace Compressor.Container;

/// <summary>Settings for writing a container.</summary>
public sealed record CmpzOptions
{
    /// <summary>
    /// Codec name, or "auto": skip already-compressed formats and high-entropy blocks, DEFLATE the
    /// rest. Any block that does not shrink is stored regardless of this setting.
    /// </summary>
    public string Codec { get; init; } = "auto";

    /// <summary>Level, block size, parallelism and memory budget.</summary>
    public CompressionOptions Compression { get; init; } = CompressionOptions.Default;
}

/// <summary>What a container write produced.</summary>
/// <param name="OriginalLength">Raw bytes read.</param>
/// <param name="CompressedLength">Container bytes written.</param>
/// <param name="Blocks">Block count.</param>
/// <param name="StoredBlocks">Blocks kept raw because coding did not help.</param>
public readonly record struct CmpzSummary(long OriginalLength, long CompressedLength, int Blocks, int StoredBlocks);

/// <summary>Writes <c>.cmpz</c> containers. See <see cref="CmpzFormat"/> for the layout.</summary>
public static class CmpzWriter
{
    /// <summary>
    /// Compresses <paramref name="input"/> into a container on <paramref name="output"/> (which need not
    /// be seekable). Memory: about <c>MaxDegreeOfParallelism × 2 × BlockSize</c> plus codec state.
    /// </summary>
    public static CmpzSummary Compress(Stream input, Stream output, CmpzOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        var o = options.Compression;
        o.Validate();

        var auto = string.Equals(options.Codec, "auto", StringComparison.OrdinalIgnoreCase);
        IBlockCodec? fixedCodec = null;
        if (!auto)
        {
            if (!CodecRegistry.TryGet(options.Codec, out var c) || c is not IBlockCodec bc)
                throw new ArgumentException($"Codec '{options.Codec}' cannot be used in a container.", nameof(options));
            fixedCodec = bc;
        }

        var blockSize = o.BlockSize;
        var dop = (int)Math.Clamp(Math.Min(o.MaxDegreeOfParallelism, o.MemoryBudgetBytes / (3L * blockSize)), 1, 64);

        var raw = new byte[dop][];
        var coded = new byte[dop][];
        var rawLen = new int[dop];
        var codedLen = new int[dop];
        var codecs = new IBlockCodec[dop];
        var offsets = new List<long>();
        long position = 0, total = 0;
        var stored = 0;
        var maxCoded = Math.Max(DeflateBound(blockSize), MaxBound(blockSize));
        try
        {
            for (var i = 0; i < dop; i++)
            {
                raw[i] = ArrayPool<byte>.Shared.Rent(blockSize);
                coded[i] = ArrayPool<byte>.Shared.Rent(maxCoded);
            }

            Span<byte> header = stackalloc byte[CmpzFormat.BlockHeaderSize];
            CmpzFormat.WriteHeader(header, blockSize);
            output.Write(header);
            position += CmpzFormat.HeaderSize;

            bool? alreadyCompressed = null;
            var eof = false;
            while (!eof)
            {
                var batch = 0;
                while (batch < dop)
                {
                    var n = input.ReadAtLeast(raw[batch].AsSpan(0, blockSize), blockSize, throwOnEndOfStream: false);
                    if (n == 0)
                    {
                        eof = true;
                        break;
                    }

                    rawLen[batch++] = n;
                    total += n;
                    if (n < blockSize)
                    {
                        eof = true;
                        break;
                    }
                }

                if (batch == 0)
                    break;

                alreadyCompressed ??= auto && ContentSniffer.LooksAlreadyCompressed(raw[0].AsSpan(0, Math.Min(rawLen[0], 64)));

                void Work(int k)
                {
                    var src = raw[k].AsSpan(0, rawLen[k]);
                    var codec = fixedCodec ?? Choose(src, alreadyCompressed.Value);
                    var len = -1;
                    if (codec.Id != CodecId.Stored)
                    {
                        len = codec.CompressBlock(src, coded[k], o);
                        if (len >= src.Length)
                            len = -1;
                    }

                    codecs[k] = len < 0 ? StoredCodec.Instance : codec;
                    codedLen[k] = len;
                }

                if (batch == 1)
                    Work(0);
                else
                    Parallel.For(0, batch, new ParallelOptions { MaxDegreeOfParallelism = dop }, Work);

                for (var k = 0; k < batch; k++)
                {
                    var src = raw[k].AsSpan(0, rawLen[k]);
                    var isStored = codedLen[k] < 0;
                    var payload = isStored ? src : coded[k].AsSpan(0, codedLen[k]);
                    if (isStored)
                        stored++;
                    CmpzFormat.WriteBlockHeader(header, codecs[k].Id, src.Length, payload.Length, Crc32C.Update(0, src));
                    offsets.Add(position);
                    output.Write(header);
                    output.Write(payload);
                    position += CmpzFormat.BlockHeaderSize + payload.Length;
                }
            }

            output.WriteByte(CmpzFormat.EndOfBlocks);
            position++;

            var indexOffset = position;
            var index = new byte[8 * offsets.Count];
            for (var i = 0; i < offsets.Count; i++)
                System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(index.AsSpan(8 * i), offsets[i]);
            output.Write(index);
            Span<byte> footer = stackalloc byte[CmpzFormat.FooterSize];
            CmpzFormat.WriteFooter(footer, indexOffset, total, offsets.Count, Crc32C.Update(0, index));
            output.Write(footer);
            position += index.Length + CmpzFormat.FooterSize;
            return new CmpzSummary(total, position, offsets.Count, stored);
        }
        finally
        {
            for (var i = 0; i < dop; i++)
            {
                if (raw[i] is not null)
                    ArrayPool<byte>.Shared.Return(raw[i]);
                if (coded[i] is not null)
                    ArrayPool<byte>.Shared.Return(coded[i]);
            }
        }
    }

    /// <summary>Auto mode's codec choice for one block.</summary>
    private static IBlockCodec Choose(ReadOnlySpan<byte> block, bool alreadyCompressed)
    {
        if (alreadyCompressed || ContentSniffer.EntropyQ16(block) >= ContentSniffer.IncompressibleEntropyQ16)
            return StoredCodec.Instance;
        return Codecs.Deflate.DeflateCodec.Instance;
    }

    private static int DeflateBound(int n) => Codecs.Deflate.DeflateCodec.Instance.GetMaxCompressedLength(n);

    private static int MaxBound(int n)
    {
        var max = n;
        foreach (var c in CodecRegistry.All)
        {
            if (c is IBlockCodec b)
                max = Math.Max(max, b.GetMaxCompressedLength(n));
        }

        return max;
    }
}
