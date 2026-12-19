using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace WebApi.Hashing;

/// <summary>
/// Fast content sample for large-file dedupe without reading the whole object.
/// Fingerprint = SHA-256( LE64(size) || head[0..N) || tail[size-N..size) ).
/// When size ≤ 2N the entire file is hashed (head covers all; tail is empty).
/// </summary>
public static class ContentFingerprint
{
    public const int DefaultSampleBytes = 1 * 1024 * 1024; // 1 MiB

    private const int ReadBufferBytes = 128 * 1024;

    public static string ComputeFromSamples(long totalSize, ReadOnlySpan<byte> head, ReadOnlySpan<byte> tail)
    {
        // Incremental hashing equals hashing the concatenation, without copying samples into one buffer.
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendSize(sha, totalSize);
        sha.AppendData(head);
        sha.AppendData(tail);
        return Finish(sha);
    }

    public static async Task<string> ComputeFromFileAsync(
        string path,
        long expectedSize,
        int sampleBytes = DefaultSampleBytes,
        CancellationToken ct = default)
    {
        await using var fs = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 0, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await ComputeFromStreamAsync(fs, expectedSize, sampleBytes, ct);
    }

    /// <summary>
    /// Same as <see cref="ComputeFromFileAsync"/> over any seekable stream of the original bytes,
    /// e.g. a decompressing view of a stored <c>.cmpz</c> file.
    /// </summary>
    public static async Task<string> ComputeFromStreamAsync(
        Stream fs,
        long expectedSize,
        int sampleBytes = DefaultSampleBytes,
        CancellationToken ct = default)
    {
        if (fs.Length != expectedSize && expectedSize > 0)
            expectedSize = fs.Length;

        var n = sampleBytes;
        if (expectedSize <= 0)
            return ComputeFromSamples(0, ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty);

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendSize(sha, expectedSize);

        var buffer = ArrayPool<byte>.Shared.Rent(ReadBufferBytes);
        try
        {
            if (expectedSize <= n * 2L)
            {
                await AppendExactlyAsync(sha, fs, expectedSize, buffer, ct);
            }
            else
            {
                await AppendExactlyAsync(sha, fs, n, buffer, ct);
                fs.Seek(expectedSize - n, SeekOrigin.Begin);
                await AppendExactlyAsync(sha, fs, n, buffer, ct);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return Finish(sha);
    }

    private static void AppendSize(IncrementalHash sha, long size)
    {
        Span<byte> sizeLe = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(sizeLe, size);
        sha.AppendData(sizeLe);
    }

    private static string Finish(IncrementalHash sha)
    {
        Span<byte> hash = stackalloc byte[32];
        sha.GetHashAndReset(hash);
        return Convert.ToHexStringLower(hash);
    }

    private static async Task AppendExactlyAsync(
        IncrementalHash sha, Stream source, long count, byte[] buffer, CancellationToken ct)
    {
        while (count > 0)
        {
            var want = (int)Math.Min(buffer.Length, count);
            await source.ReadExactlyAsync(buffer.AsMemory(0, want), ct);
            sha.AppendData(buffer, 0, want);
            count -= want;
        }
    }

    public static string? Normalize(string? fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint))
            return null;

        var normalized = fingerprint.Trim().ToLowerInvariant();
        if (normalized.StartsWith("fp:", StringComparison.Ordinal) ||
            normalized.StartsWith("sample:", StringComparison.Ordinal))
        {
            var idx = normalized.IndexOf(':');
            normalized = normalized[(idx + 1)..];
        }

        if (normalized.Length != 64 || !normalized.All(Uri.IsHexDigit))
            throw new ArgumentException(
                "contentFingerprint must be a 64-character hex SHA-256 string",
                nameof(fingerprint));

        return normalized;
    }
}
