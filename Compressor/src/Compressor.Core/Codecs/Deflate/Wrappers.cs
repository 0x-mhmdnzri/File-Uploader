using System.Buffers;
using System.Buffers.Binary;
using Compressor.Abstractions;
using Compressor.IO;

namespace Compressor.Codecs.Deflate;

/// <summary>gzip (RFC 1952): a header, DEFLATE data, then CRC-32 and size of the original bytes.</summary>
public static class GzipFormat
{
    private const int MaxHeaderField = 64 * 1024;

    /// <summary>Compresses <paramref name="input"/> into a single gzip member. The header carries no file name and an mtime of 0, so output is deterministic.</summary>
    public static void Compress(Stream input, Stream output, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        // XFL: 2 = maximum compression, 4 = fastest (informational only).
        var xfl = options.Level >= 9 ? (byte)2 : options.Level == 1 ? (byte)4 : (byte)0;
        output.Write([0x1F, 0x8B, 8, 0, 0, 0, 0, 0, xfl, 255]);

        uint crc = 0, size = 0;
        using (var deflater = new Deflater(output, options.Level))
        {
            DeflateCodec.CompressStream(input, deflater, chunk =>
            {
                crc = Crc32.Update(crc, chunk);
                size += (uint)chunk.Length; // ISIZE is the size modulo 2^32
            });
            deflater.Finish();
        }

        Span<byte> trailer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(trailer, crc);
        BinaryPrimitives.WriteUInt32LittleEndian(trailer[4..], size);
        output.Write(trailer);
    }

    /// <summary>Decompresses one or more concatenated gzip members, verifying each CRC-32 and size.</summary>
    public static void Decompress(Stream input, Stream output, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            var reader = new LsbBitReader(input, buffer);
            long total = 0;
            Span<byte> h = stackalloc byte[10];
            Span<byte> x = stackalloc byte[2];
            Span<byte> t = stackalloc byte[8];
            do
            {
                reader.ReadAlignedBytes(h);
                if (h[0] != 0x1F || h[1] != 0x8B)
                    throw DecodeErrors.Corrupt("Not a gzip stream.");
                if (h[2] != 8)
                    throw DecodeErrors.Corrupt($"Unsupported gzip compression method {h[2]}.");
                var flg = h[3];
                if ((flg & 0xE0) != 0)
                    throw DecodeErrors.Corrupt("Reserved gzip flag bits are set.");
                if ((flg & 4) != 0)
                {
                    reader.ReadAlignedBytes(x);
                    Skip(reader, BinaryPrimitives.ReadUInt16LittleEndian(x));
                }

                if ((flg & 8) != 0)
                    SkipZeroTerminated(reader);
                if ((flg & 16) != 0)
                    SkipZeroTerminated(reader);
                if ((flg & 2) != 0)
                    Skip(reader, 2);

                var inflater = new Inflater(reader, output, limits.MaxOutputBytes - total, OutputChecksum.Crc32);
                inflater.Run();
                reader.AlignToByte();
                reader.ReadAlignedBytes(t);
                if (BinaryPrimitives.ReadUInt32LittleEndian(t) != inflater.Checksum)
                    throw DecodeErrors.Corrupt("gzip CRC-32 mismatch.");
                if (BinaryPrimitives.ReadUInt32LittleEndian(t[4..]) != (uint)inflater.TotalOutput)
                    throw DecodeErrors.Corrupt("gzip size mismatch.");
                total += inflater.TotalOutput;
            }
            while (!reader.IsAtEnd());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void Skip(LsbBitReader reader, int count)
    {
        Span<byte> one = stackalloc byte[1];
        for (var i = 0; i < count; i++)
            reader.ReadAlignedBytes(one);
    }

    private static void SkipZeroTerminated(LsbBitReader reader)
    {
        Span<byte> one = stackalloc byte[1];
        for (var i = 0; i < MaxHeaderField; i++)
        {
            reader.ReadAlignedBytes(one);
            if (one[0] == 0)
                return;
        }

        throw DecodeErrors.Corrupt("gzip header field is too long.");
    }
}

/// <summary>zlib (RFC 1950): a 2-byte header, DEFLATE data, then the big-endian Adler-32 of the original bytes.</summary>
public static class ZlibFormat
{
    /// <summary>Compresses <paramref name="input"/> as a zlib stream (32 KiB window, no preset dictionary).</summary>
    public static void Compress(Stream input, Stream output, CompressionOptions options)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        const int cmf = 0x78; // CM = 8 (deflate), CINFO = 7 (32 KiB window)
        var flevel = options.Level switch { 1 => 0, <= 5 => 1, 6 => 2, _ => 3 };
        var flg = flevel << 6;
        flg += (31 - (((cmf << 8) + flg) % 31)) % 31; // FCHECK makes the 16-bit header a multiple of 31
        output.Write([(byte)cmf, (byte)flg]);

        uint adler = 1;
        using (var deflater = new Deflater(output, options.Level))
        {
            DeflateCodec.CompressStream(input, deflater, chunk => adler = Adler32.Update(adler, chunk));
            deflater.Finish();
        }

        Span<byte> trailer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(trailer, adler);
        output.Write(trailer);
    }

    /// <summary>Decompresses a zlib stream and verifies its Adler-32.</summary>
    public static void Decompress(Stream input, Stream output, DecompressionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            var reader = new LsbBitReader(input, buffer);
            Span<byte> h = stackalloc byte[2];
            reader.ReadAlignedBytes(h);
            if ((h[0] & 0x0F) != 8 || h[0] >> 4 > 7)
                throw DecodeErrors.Corrupt("Not a zlib/deflate stream.");
            if (((h[0] << 8) | h[1]) % 31 != 0)
                throw DecodeErrors.Corrupt("zlib header check failed.");
            if ((h[1] & 0x20) != 0)
                throw DecodeErrors.Corrupt("zlib preset dictionaries are not supported.");

            var inflater = new Inflater(reader, output, limits.MaxOutputBytes, OutputChecksum.Adler32);
            inflater.Run();
            reader.AlignToByte();
            Span<byte> t = stackalloc byte[4];
            reader.ReadAlignedBytes(t);
            if (BinaryPrimitives.ReadUInt32BigEndian(t) != inflater.Checksum)
                throw DecodeErrors.Corrupt("zlib Adler-32 mismatch.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
