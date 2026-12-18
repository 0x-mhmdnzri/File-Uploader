using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading;
using System.IO.Pipelines;
using System.IO.MemoryMappedFiles;
using Microsoft.Extensions.Options;
using WebApi.Interfaces;

namespace WebApi.Storages;

/// <summary>
/// Own data-plane storage on a local or <b>shared</b> filesystem.
/// Part layout (P4.2 / D5): <c>{TempPath}/{uploadId}/part/{index}</c>
/// </summary>
public sealed class FileSystemStorage : IFileStorage, IDisposable
{
    private readonly StorageOptions _options;
    private readonly IFileHasher _hasher;
    private readonly SemaphoreSlim _diskGate;
    private const int BufferSize = 1 * 1024 * 1024;

    public FileSystemStorage(IOptions<StorageOptions> options, IFileHasher hasher)
    {
        _options = options.Value;
        _hasher = hasher;

        var maxIo = _options.MaxConcurrentDiskIo > 0
            ? _options.MaxConcurrentDiskIo
            : Math.Clamp(Environment.ProcessorCount, 2, 16);

        _diskGate = new SemaphoreSlim(maxIo, maxIo);
    }

    public void Dispose() => _diskGate.Dispose();

    private string SessionTempDir(Guid uploadId) =>
        Path.Combine(_options.TempPath, uploadId.ToString("N"));

    private string PartDir(Guid uploadId) =>
        Path.Combine(SessionTempDir(uploadId), "part");

    private string PartPath(Guid uploadId, int chunkIndex) =>
        Path.Combine(PartDir(uploadId), chunkIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public Task EnsureDirectoriesAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(_options.TempPath);
        Directory.CreateDirectory(_options.FinalPath);
        return Task.CompletedTask;
    }

    public Task EnsureSessionDirectoriesAsync(Guid uploadId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(PartDir(uploadId));
        return Task.CompletedTask;
    }

    public Task SaveChunkAsync(Guid uploadId, int chunkIndex, Stream data, CancellationToken ct = default)
    {
        Directory.CreateDirectory(PartDir(uploadId));
        return WriteChunkAsync(PartPath(uploadId, chunkIndex), data, ct);
    }

    internal FileStream? TryAcquireWriteLock(Guid uploadId, int chunkIndex = -1)
    {
        // Keep the lock files outside session cleanup. Never unlink a lock file
        // while a process could still hold an open handle to it.
        var directory = Path.Combine(_options.TempPath, ".locks");
        Directory.CreateDirectory(directory);
        var stripe = (uint)HashCodeForLock(uploadId, chunkIndex) % 65536;
        try
        {
            return new FileStream(Path.Combine(directory, stripe.ToString("x4")),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        // FileShare.None uses flock on Unix and an exclusive share mode on Windows.
        catch (IOException ex) when (ex.HResult is 11 or 35 ||
                                     (uint)ex.HResult is 0x80070020 or 0x80070021)
        {
            return null;
        }
    }

    private static int HashCodeForLock(Guid uploadId, int chunkIndex) =>
        unchecked(uploadId.GetHashCode() * 397 ^ chunkIndex);

    public async Task<bool> PublishChunkAsync(Guid uploadId, int index, Stream data,
        long expectedSize, Action validate, CancellationToken ct)
    {
        FileStream? lease;
        while ((lease = TryAcquireWriteLock(uploadId, index)) is null)
            await Task.Delay(TimeSpan.FromMilliseconds(25), ct);

        using (lease)
        {
            var path = PartPath(uploadId, index);
            if (File.Exists(path))
                return false;

            var pending = path + ".pending";
            try
            {
                await WriteChunkAsync(pending, data, ct, expectedSize);
                validate();
                ct.ThrowIfCancellationRequested();
                File.Move(pending, path);
                return true;
            }
            finally
            {
                if (File.Exists(pending))
                    File.Delete(pending);
            }
        }
    }

    private async Task WriteChunkAsync(string filePath, Stream data, CancellationToken ct, long? expectedSize = null)
    {
        await _diskGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                // bufferSize 0: the pooled buffer below is the only buffer. A FileStream buffer
                // would allocate a fresh 1 MiB LOH array per chunk because body reads are small.
                await using var fs = new FileStream(
                    filePath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 0,
                    options: FileOptions.Asynchronous | FileOptions.SequentialScan);

                int read;
                while ((read = await data.ReadAtLeastAsync(buffer.AsMemory(0, BufferSize), BufferSize,
                           throwOnEndOfStream: false, ct).ConfigureAwait(false)) > 0)
                {
                    if (expectedSize is long limit && fs.Position + read > limit)
                        throw new InvalidOperationException($"Chunk exceeds its expected size of {limit} bytes.");

                    await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }

                if (expectedSize is long size && fs.Position != size)
                    throw new InvalidOperationException($"Chunk must contain {size} bytes.");

                await fs.FlushAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        finally
        {
            _diskGate.Release();
        }
    }

    public async Task SaveChunkAsync(Guid uploadId, int chunkIndex, PipeReader reader, CancellationToken ct = default)
    {
        await _diskGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Part directory is pre-created in EnsureSessionDirectoriesAsync (called from Initiate)
            var filePath = PartPath(uploadId, chunkIndex);

            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                await using var fs = new FileStream(
                    filePath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: BufferSize,
                    options: FileOptions.Asynchronous | FileOptions.SequentialScan);

                while (true)
                {
                    var result = await reader.ReadAsync(ct).ConfigureAwait(false);
                    var bufferRead = result.Buffer;

                    if (bufferRead.IsEmpty && result.IsCompleted)
                        break;

                    foreach (var segment in bufferRead)
                    {
                        await fs.WriteAsync(segment, ct).ConfigureAwait(false);
                    }

                    reader.AdvanceTo(bufferRead.End);

                    if (result.IsCompleted)
                        break;
                }

                await fs.FlushAsync(ct).ConfigureAwait(false);
                await reader.CompleteAsync().ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        finally
        {
            _diskGate.Release();
        }
    }

    public Task DeleteChunkAsync(Guid uploadId, int chunkIndex, CancellationToken ct = default)
    {
        var path = PartPath(uploadId, chunkIndex);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    public Task<(string Path, string Sha256Hex)> MergeAsync(
        Guid uploadId,
        string fileName,
        int totalChunks,
        long totalSize,
        int chunkSize,
        bool computeHash = true,
        CancellationToken ct = default)
    {
        if (!computeHash)
            return MergeParallelThenHashAsync(uploadId, fileName, totalChunks, totalSize, chunkSize, hash: false, ct);

        return _options.SinglePassMergeAndHash
            ? MergeSinglePassAsync(uploadId, fileName, totalChunks, totalSize, ct)
            : MergeParallelThenHashAsync(uploadId, fileName, totalChunks, totalSize, chunkSize, hash: true, ct);
    }

    private async Task<(string Path, string Sha256Hex)> MergeSinglePassAsync(
        Guid uploadId,
        string fileName,
        int totalChunks,
        long totalSize,
        CancellationToken ct)
    {
        Directory.CreateDirectory(_options.FinalPath);
        var finalPath = ResolveFinalPath(uploadId, fileName);

        await _diskGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                await using var finalFs = new FileStream(
                    finalPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: BufferSize,
                    options: FileOptions.Asynchronous | FileOptions.SequentialScan);

                finalFs.SetLength(totalSize);

                using var sha = SHA256.Create();
                long written = 0;

                for (var i = 0; i < totalChunks; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var partPath = PartPath(uploadId, i);
                    if (!File.Exists(partPath))
                        throw new InvalidOperationException($"Missing chunk {i} for upload {uploadId}");

                    await using var partFs = new FileStream(
                        partPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: BufferSize,
                        options: FileOptions.Asynchronous | FileOptions.SequentialScan);

                    int read;
                    while ((read = await partFs.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
                    {
                        await finalFs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        sha.TransformBlock(buffer, 0, read, null, 0);
                        written += read;
                    }
                }

                await finalFs.FlushAsync(ct).ConfigureAwait(false);

                if (written != totalSize)
                {
                    throw new InvalidOperationException(
                        $"Single-pass merge size mismatch. Expected {totalSize}, wrote {written}.");
                }

                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                var hex = Convert.ToHexString(sha.Hash!).ToLowerInvariant();

                return (finalPath, hex);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
        finally
        {
            _diskGate.Release();
        }
    }

    private async Task<(string Path, string Sha256Hex)> MergeParallelThenHashAsync(
        Guid uploadId,
        string fileName,
        int totalChunks,
        long totalSize,
        int chunkSize,
        bool hash,
        CancellationToken ct)
    {
        Directory.CreateDirectory(_options.FinalPath);
        var finalPath = ResolveFinalPath(uploadId, fileName);

        // Pre-allocate the final file so MemoryMappedFile can map the full range.
        await using (var pre = new FileStream(
                         finalPath,
                         FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         bufferSize: 4096,
                         options: FileOptions.Asynchronous))
        {
            pre.SetLength(totalSize);
            await pre.FlushAsync(ct).ConfigureAwait(false);
        }

        var parallelism = Math.Max(1, _options.MergeParallelism);
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = parallelism,
            CancellationToken = ct
        };

        // Memory-mapped parallel merge (perf 1.3): one mapping, many concurrent view streams.
        // Significantly reduces FileStream open/seek overhead on large multi-GB objects.
        using (var mmf = MemoryMappedFile.CreateFromFile(
                   finalPath,
                   FileMode.Open,
                   mapName: null,
                   capacity: totalSize,
                   access: MemoryMappedFileAccess.ReadWrite))
        {
            await Parallel.ForEachAsync(
                Enumerable.Range(0, totalChunks),
                parallelOptions,
                async (i, token) =>
                {
                    var partPath = PartPath(uploadId, i);
                    if (!File.Exists(partPath))
                        throw new InvalidOperationException($"Missing chunk {i} for upload {uploadId}");

                    var offset = (long)i * chunkSize;
                    var partLen = new FileInfo(partPath).Length;
                    var expectedLen = i == totalChunks - 1
                        ? totalSize - offset
                        : chunkSize;

                    if (partLen != expectedLen)
                    {
                        throw new InvalidOperationException(
                            $"Chunk {i} length {partLen} != expected {expectedLen}.");
                    }

                    await _diskGate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                        try
                        {
                            await using var partFs = new FileStream(
                                partPath,
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.Read,
                                bufferSize: BufferSize,
                                options: FileOptions.Asynchronous | FileOptions.SequentialScan);

                            // Write directly into the memory-mapped view for this chunk's range.
                            await using var view = mmf.CreateViewStream(
                                offset,
                                partLen,
                                MemoryMappedFileAccess.Write);

                            long copied = 0;
                            int read;
                            while ((read = await partFs.ReadAsync(buffer.AsMemory(0, BufferSize), token).ConfigureAwait(false)) > 0)
                            {
                                await view.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                                copied += read;
                            }

                            await view.FlushAsync(token).ConfigureAwait(false);

                            if (copied != partLen)
                            {
                                throw new InvalidOperationException(
                                    $"Chunk {i} short write: copied {copied}, part length {partLen}.");
                            }
                        }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(buffer);
                        }
                    }
                    finally
                    {
                        _diskGate.Release();
                    }
                }).ConfigureAwait(false);
        } // dispose MMF → flush mapping to disk

        var finalInfo = new FileInfo(finalPath);
        if (finalInfo.Length != totalSize)
        {
            throw new InvalidOperationException(
                $"Parallel merge size mismatch. Expected {totalSize}, file length {finalInfo.Length}.");
        }

        string sha256Hex = string.Empty;
        if (hash)
            sha256Hex = await _hasher.ComputeSha256Async(finalPath, ct).ConfigureAwait(false);

        return (finalPath, sha256Hex);
    }

    private string ResolveFinalPath(Guid uploadId, string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        return Path.Combine(_options.FinalPath, $"{uploadId:N}_{safeName}");
    }

    public Task<string> ComputeSha256Async(string filePath, CancellationToken ct = default)
        => _hasher.ComputeSha256Async(filePath, ct);

    public Task DeleteTempFolderAsync(Guid uploadId, CancellationToken ct = default)
    {
        var folder = SessionTempDir(uploadId);
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        return Task.CompletedTask;
    }

    public Task<Stream?> OpenFinalFileAsync(string fileName, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.Combine(_options.FinalPath, Path.GetFileName(fileName));
        try
        {
            // Unbuffered: callers read with their own buffers (download copy loop, 4-byte signature check).
            return Task.FromResult<Stream?>(new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read, bufferSize: 0, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
    }

    public Task DeleteFinalFileAsync(string fileName, CancellationToken ct = default)
    {
        var path = Path.Combine(_options.FinalPath, Path.GetFileName(fileName));
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    public Task<bool> FinalObjectExistsAsync(string fileName, long? expectedSize = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return Task.FromResult(false);

        // Accept absolute path from merge or bare file name stored in FinalFileName.
        var path = Path.IsPathRooted(fileName)
            ? fileName
            : Path.Combine(_options.FinalPath, Path.GetFileName(fileName));

        if (!File.Exists(path))
            return Task.FromResult(false);

        if (expectedSize is long size && new FileInfo(path).Length != size)
            return Task.FromResult(false);

        return Task.FromResult(true);
    }

    public Task<string> GetTempFolderAsync(Guid uploadId) =>
        Task.FromResult(SessionTempDir(uploadId));

    public Task<bool> ChunkExistsAsync(Guid uploadId, int chunkIndex) =>
        Task.FromResult(File.Exists(PartPath(uploadId, chunkIndex)));

    public Task<IReadOnlyCollection<int>> GetExistingChunkIndexesAsync(Guid uploadId, CancellationToken ct = default)
    {
        var dir = PartDir(uploadId);
        if (!Directory.Exists(dir))
            return Task.FromResult<IReadOnlyCollection<int>>(Array.Empty<int>());

        var indexes = new List<int>();

        foreach (var file in Directory.EnumerateFiles(dir))
        {
            ct.ThrowIfCancellationRequested();

            var name = Path.GetFileName(file);
            if (name is null)
                continue;

            if (int.TryParse(name, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var index) && index >= 0)
            {
                indexes.Add(index);
            }
        }

        return Task.FromResult<IReadOnlyCollection<int>>(indexes);
    }

    public async Task<(IReadOnlyCollection<int> Missing, long BytesOnDisk)> VerifyChunksParallelAsync(
        Guid uploadId,
        int totalChunks,
        CancellationToken ct = default)
    {
        var missing = new ConcurrentBag<int>();
        long bytesOnDisk = 0;

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, _options.MergeParallelism),
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(
            Enumerable.Range(0, totalChunks),
            options,
            (i, token) =>
            {
                var partPath = PartPath(uploadId, i);
                if (!File.Exists(partPath))
                    missing.Add(i);
                else
                    Interlocked.Add(ref bytesOnDisk, new FileInfo(partPath).Length);

                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return (missing, bytesOnDisk);
    }
}
