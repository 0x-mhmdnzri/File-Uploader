using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Threading;
using System.IO.Pipelines;
using System.IO.Hashing;
using System.IO.MemoryMappedFiles;
using Compressor.Abstractions;
using Compressor.Container;
using Microsoft.Extensions.Options;
using WebApi.Interfaces;

namespace WebApi.Storages;

/// <summary>
/// Own data-plane storage on a local or <b>shared</b> filesystem.
/// Part layout (P4.2 / D5): <c>{TempPath}/{uploadId}/part/{index}</c>
/// <para>
/// Final files are stored compressed as <c>{uploadId}_{name}.cmpz</c> when
/// <see cref="StorageOptions.Compression"/> is enabled. <see cref="OpenFinalFileAsync"/> returns a
/// seekable, decompressing stream for them, so callers (downloads with Range, signature and
/// fingerprint checks) always see the original bytes.
/// </para>
/// </summary>
public sealed class FileSystemStorage : IFileStorage, IDisposable
{
    private readonly StorageOptions _options;
    private readonly IFileHasher _hasher;
    private readonly SemaphoreSlim _diskGate;
    private const int BufferSize = 1 * 1024 * 1024;

    /// <summary>Suffix of final files stored in the .cmpz container.</summary>
    public const string CompressedSuffix = ".cmpz";

    public static bool IsCompressedName(string fileName) =>
        fileName.EndsWith(CompressedSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The final file name without the storage suffix (for Content-Type and display).</summary>
    public static string OriginalName(string finalFileName) =>
        IsCompressedName(finalFileName) ? finalFileName[..^CompressedSuffix.Length] : finalFileName;

    public FileSystemStorage(IOptions<StorageOptions> options, IFileHasher hasher)
    {
        _options = options.Value;
        _hasher = hasher;

        var maxIo = _options.MaxConcurrentDiskIo > 0
            ? _options.MaxConcurrentDiskIo
            : Math.Clamp(Environment.ProcessorCount, 2, 16);

        _diskGate = new SemaphoreSlim(maxIo, maxIo);
    }

    public void Dispose()
    {
        _diskGate.Dispose();
        _noCompletions.Dispose();
    }

    // Completions running on this instance. Background compression waits while there are any.
    private readonly Lock _completionsLock = new();
    private readonly ManualResetEventSlim _noCompletions = new(initialState: true, spinCount: 0);
    private int _completions;

    /// <summary>Marks an upload as completing until disposed, so background compression yields to it.</summary>
    public IDisposable BeginCompletion()
    {
        lock (_completionsLock)
        {
            if (++_completions == 1)
                _noCompletions.Reset();
        }

        return new Completion(this);
    }

    private sealed class Completion(FileSystemStorage owner) : IDisposable
    {
        private FileSystemStorage? _owner = owner;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is not { } storage)
                return;
            lock (storage._completionsLock)
            {
                if (--storage._completions == 0)
                    storage._noCompletions.Set();
            }
        }
    }

    /// <summary>
    /// Pause point of one background compression, called between blocks on its own thread. It owns the
    /// disk slot and gives it up while waiting: with MaxConcurrentDiskIo = 1 the completion needs that slot.
    /// </summary>
    private sealed class CompressionPause(FileSystemStorage storage, CancellationToken ct) : IDisposable
    {
        private TimeSpan _left = TimeSpan.FromSeconds(Math.Max(0, storage._options.Compression.MaxPauseSeconds));
        private bool _holdsSlot;

        public void AcquireSlot()
        {
            storage._diskGate.Wait(ct);
            _holdsSlot = true;
        }

        public void WaitForCompletions()
        {
            ct.ThrowIfCancellationRequested();
            while (_left > TimeSpan.Zero && !storage._noCompletions.IsSet)
            {
                ReleaseSlot();
                var start = Stopwatch.GetTimestamp();
                storage._noCompletions.Wait(_left, ct);
                _left -= Stopwatch.GetElapsedTime(start);
                AcquireSlot();
            }
        }

        private void ReleaseSlot()
        {
            if (!_holdsSlot)
                return;
            _holdsSlot = false;
            storage._diskGate.Release();
        }

        public void Dispose() => ReleaseSlot();
    }

    /// <summary>Read-only view of a file that offers a pause before every read.</summary>
    private sealed class PausingReadStream(Stream inner, CompressionPause pause) : Stream
    {
        public override int Read(Span<byte> buffer)
        {
            pause.WaitForCompletions();
            return inner.Read(buffer);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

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
        if (_options.Compression is { Enabled: true, Background: false })
            return MergeCompressedAsync(uploadId, fileName, totalChunks, totalSize, computeHash, ct);

        // The sequential pass copies through one pooled buffer. The parallel path maps the file, and its
        // dirty mapped pages (MergeParallelism x chunk size) count as working set.
        return _options.SinglePassMergeAndHash
            ? MergeSinglePassAsync(uploadId, fileName, totalChunks, totalSize, chunkSize, computeHash, ct)
            : MergeParallelThenHashAsync(uploadId, fileName, totalChunks, totalSize, chunkSize, computeHash, ct);
    }

    private async Task<(string Path, string Sha256Hex)> MergeSinglePassAsync(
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

                using var sha = hash ? SHA256.Create() : null;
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

                    // Without a hash of the result, a wrong-sized part is the only sign of a bad merge.
                    var expectedLen = i == totalChunks - 1 ? totalSize - (long)i * chunkSize : chunkSize;
                    if (!hash && partFs.Length != expectedLen)
                        throw new InvalidOperationException($"Chunk {i} length {partFs.Length} != expected {expectedLen}.");

                    int read;
                    while ((read = await partFs.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
                    {
                        await finalFs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        sha?.TransformBlock(buffer, 0, read, null, 0);
                        written += read;
                    }
                }

                await finalFs.FlushAsync(ct).ConfigureAwait(false);
                // The parts are deleted after the merge. The mapped path flushed its views to disk first; keep that.
                if (!hash)
                    finalFs.Flush(flushToDisk: true);

                if (written != totalSize)
                {
                    throw new InvalidOperationException(
                        $"Single-pass merge size mismatch. Expected {totalSize}, wrote {written}.");
                }

                if (sha is null)
                    return (finalPath, string.Empty);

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

    private string ResolveFinalPath(Guid uploadId, string fileName, bool compressed = false)
    {
        var safeName = Path.GetFileName(fileName);
        // An uncompressed upload literally named *.cmpz must not be mistaken for a container.
        var suffix = compressed ? CompressedSuffix : IsCompressedName(safeName) ? ".raw" : "";
        return Path.Combine(_options.FinalPath, $"{uploadId:N}_{safeName}{suffix}");
    }

    /// <summary>
    /// Reads the parts in order and returns their SHA-256 and XXH128 (lowercase hex) and total length.
    /// Writes nothing: used to detect a duplicate before deciding to store anything.
    /// </summary>
    public async Task<PartSignatures> ComputePartSignaturesAsync(Guid uploadId, int totalChunks, CancellationToken ct = default)
    {
        await _diskGate.WaitAsync(ct).ConfigureAwait(false);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var xxh = new XxHash128();
            long total = 0;
            for (var i = 0; i < totalChunks; i++)
            {
                ct.ThrowIfCancellationRequested();
                var partPath = PartPath(uploadId, i);
                if (!File.Exists(partPath))
                    throw new InvalidOperationException($"Missing chunk {i} for upload {uploadId}");

                await using var partFs = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 0, FileOptions.Asynchronous | FileOptions.SequentialScan);
                int read;
                while ((read = await partFs.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    xxh.Append(buffer.AsSpan(0, read));
                    total += read;
                }
            }

            return new PartSignatures(
                Convert.ToHexStringLower(sha.GetHashAndReset()),
                Convert.ToHexStringLower(xxh.GetCurrentHash()),
                total);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            _diskGate.Release();
        }
    }

    /// <summary>
    /// Streams the parts in order through the .cmpz writer into <c>{final}.pending</c>, then renames it.
    /// Memory: about MaxDegreeOfParallelism × 2 × BlockSizeBytes plus codec state, independent of file size.
    /// </summary>
    private async Task<(string Path, string Sha256Hex)> MergeCompressedAsync(
        Guid uploadId,
        string fileName,
        int totalChunks,
        long totalSize,
        bool hash,
        CancellationToken ct)
    {
        Directory.CreateDirectory(_options.FinalPath);
        var finalPath = ResolveFinalPath(uploadId, fileName, compressed: true);
        var pending = finalPath + ".pending";
        var cmpzOptions = CmpzOptionsFor(totalSize);

        var paths = Enumerable.Range(0, totalChunks).Select(i => PartPath(uploadId, i)).ToArray();
        await _diskGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sha256Hex = await Task.Run(() =>
            {
                using var sha = hash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
                using var parts = new PartsReadStream(paths, sha, ct);
                using (var output = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None,
                           bufferSize: 256 * 1024, FileOptions.SequentialScan))
                {
                    CmpzWriter.Compress(parts, output, cmpzOptions);
                    output.Flush(flushToDisk: true);
                }

                if (parts.BytesRead != totalSize)
                    throw new InvalidOperationException(
                        $"Compressed merge size mismatch. Expected {totalSize}, read {parts.BytesRead}.");
                return sha is null ? string.Empty : Convert.ToHexStringLower(sha.GetHashAndReset());
            }, ct).ConfigureAwait(false);

            File.Move(pending, finalPath, overwrite: true);
            return (finalPath, sha256Hex);
        }
        finally
        {
            if (File.Exists(pending))
                File.Delete(pending);
            _diskGate.Release();
        }
    }

    private CmpzOptions CmpzOptionsFor(long totalSize)
    {
        var c = _options.Compression;
        return new CmpzOptions
        {
            Codec = c.Codec,
            Compression = CompressionOptions.Default with
            {
                Level = c.LargeFileThresholdBytes > 0 && totalSize > c.LargeFileThresholdBytes ? c.LargeFileLevel : c.Level,
                BlockSize = c.BlockSizeBytes,
                MaxDegreeOfParallelism = Math.Max(1, c.MaxDegreeOfParallelism),
            },
        };
    }

    /// <summary>
    /// Compresses an already stored plain final file into <c>{name}.cmpz</c> and returns that name.
    /// The new file is fully decoded and checked (length, and SHA-256 when known) before it is renamed
    /// into place; the plain file is left untouched (the caller repoints the DB, then deletes it later).
    /// Returns null when the plain file does not exist.
    /// </summary>
    public async Task<string?> CompressExistingFinalFileAsync(
        string fileName, long expectedSize, string? expectedSha256, CancellationToken ct = default)
    {
        var name = Path.GetFileName(fileName);
        if (IsCompressedName(name))
            return name;

        var targetName = name + CompressedSuffix;
        var target = Path.Combine(_options.FinalPath, targetName);

        // A previous run may have finished the file but crashed before updating the DB.
        if (File.Exists(target))
        {
            if (await FinalObjectExistsAsync(targetName, expectedSize, ct).ConfigureAwait(false))
                return targetName;
            File.Delete(target);
        }

        var source = Path.Combine(_options.FinalPath, name);
        if (!File.Exists(source))
            return null;

        var pending = target + ".pending";
        try
        {
            // A dedicated thread: this is long synchronous work, and on one core the pool starts with one thread.
            await Task.Factory.StartNew(() =>
            {
                using var pause = new CompressionPause(this, ct);
                pause.AcquireSlot();
                using (var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                           FileShare.Read | FileShare.Delete, bufferSize: 0, FileOptions.SequentialScan))
                using (var output = new FileStream(pending, FileMode.Create, FileAccess.Write, FileShare.None,
                           bufferSize: 256 * 1024, FileOptions.SequentialScan))
                {
                    if (input.Length != expectedSize)
                        throw new InvalidDataException($"Stored file {name} has {input.Length} bytes, expected {expectedSize}.");
                    CmpzWriter.Compress(new PausingReadStream(input, pause), output, CmpzOptionsFor(expectedSize));
                    output.Flush(flushToDisk: true);
                }

                // Decode everything once more: only a verified container replaces the original.
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using (var check = new FileStream(pending, FileMode.Open, FileAccess.Read, FileShare.Read,
                           bufferSize: 0, FileOptions.SequentialScan))
                using (var sink = new HashingSink(sha))
                {
                    var decoded = CmpzReader.Decompress(new PausingReadStream(check, pause), sink, ReadLimits);
                    if (decoded != expectedSize)
                        throw new InvalidDataException($"Verification of {targetName} decoded {decoded} bytes, expected {expectedSize}.");
                }

                var actual = Convert.ToHexStringLower(sha.GetHashAndReset());
                if (!string.IsNullOrEmpty(expectedSha256) &&
                    !string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Verification of {targetName}: SHA-256 {actual} != stored {expectedSha256}.");
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);

            File.Move(pending, target, overwrite: true);
            return targetName;
        }
        finally
        {
            if (File.Exists(pending))
                File.Delete(pending);
        }
    }

    /// <summary>
    /// Plain final files whose <c>.cmpz</c> replacement has existed for at least <paramref name="grace"/>.
    /// The caller deletes those no DB row names any more.
    /// </summary>
    public IReadOnlyList<string> FindSupersededFinalFiles(TimeSpan grace)
    {
        if (!Directory.Exists(_options.FinalPath))
            return [];

        var cutoff = DateTime.UtcNow - grace;
        var result = new List<string>();
        foreach (var compressed in Directory.EnumerateFiles(_options.FinalPath, "*" + CompressedSuffix))
        {
            var plain = compressed[..^CompressedSuffix.Length];
            if (File.Exists(plain) && File.GetLastWriteTimeUtc(compressed) <= cutoff)
                result.Add(Path.GetFileName(plain));
        }

        return result;
    }

    /// <summary>Deletes <c>*.pending</c> leftovers of crashed writes older than <paramref name="age"/>.</summary>
    public int DeleteStalePendingFiles(TimeSpan age)
    {
        if (!Directory.Exists(_options.FinalPath))
            return 0;

        var cutoff = DateTime.UtcNow - age;
        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(_options.FinalPath, "*.pending"))
        {
            if (File.GetLastWriteTimeUtc(file) > cutoff)
                continue;
            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return deleted;
    }

    /// <summary>Deletes a final file; false when it is still open elsewhere (retried on a later pass).</summary>
    public bool TryDeleteFinalFile(string fileName)
    {
        try
        {
            File.Delete(Path.Combine(_options.FinalPath, Path.GetFileName(fileName)));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Write-only stream that only hashes what is written (verification without a temp copy).</summary>
    private sealed class HashingSink(IncrementalHash hash) : Stream
    {
        public override void Write(ReadOnlySpan<byte> buffer) => hash.AppendData(buffer);
        public override void Write(byte[] buffer, int offset, int count) => hash.AppendData(buffer, offset, count);
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Limits for reading our own containers: no output cap (size comes from the DB row).</summary>
    private DecompressionLimits ReadLimits => new()
    {
        MaxOutputBytes = long.MaxValue,
        MaxMemoryBytes = Math.Max(64L * 1024 * 1024, 3L * _options.Compression.BlockSizeBytes),
    };

    /// <summary>Sequential read-only view of the part files, optionally hashing what it returns.</summary>
    private sealed class PartsReadStream(string[] paths, IncrementalHash? hash, CancellationToken ct) : Stream
    {
        private int _next;
        private FileStream? _current;

        public long BytesRead { get; private set; }

        public override int Read(Span<byte> buffer)
        {
            while (true)
            {
                if (_current is null)
                {
                    if (_next == paths.Length)
                        return 0;
                    ct.ThrowIfCancellationRequested();
                    var path = paths[_next++];
                    if (!File.Exists(path))
                        throw new InvalidOperationException($"Missing part {Path.GetFileName(path)}");
                    _current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        bufferSize: 0, FileOptions.SequentialScan);
                }

                var n = _current.Read(buffer);
                if (n > 0)
                {
                    hash?.AppendData(buffer[..n]);
                    BytesRead += n;
                    return n;
                }

                _current.Dispose();
                _current = null;
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _current?.Dispose();
            base.Dispose(disposing);
        }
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
            if (IsCompressedName(path))
            {
                // Seekable and Length = original size, so Range requests decode only the blocks they need.
                var raw = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    bufferSize: 0, FileOptions.Asynchronous | FileOptions.RandomAccess);
                try
                {
                    return Task.FromResult<Stream?>(CmpzReadStream.Open(raw, ReadLimits));
                }
                catch
                {
                    raw.Dispose();
                    throw;
                }
            }

            // Unbuffered: callers read with their own buffers (download copy loop, 4-byte signature check).
            // FileShare.Delete: the compression worker may replace this file while a download reads it.
            return Task.FromResult<Stream?>(new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, bufferSize: 0, FileOptions.Asynchronous | FileOptions.SequentialScan));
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

        if (expectedSize is not long size)
            return Task.FromResult(true);

        if (!IsCompressedName(path))
            return Task.FromResult(new FileInfo(path).Length == size);

        // Compare the original length recorded in the container (validates header, index and footer).
        try
        {
            using var stream = CmpzReadStream.Open(
                new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0), ReadLimits);
            return Task.FromResult(stream.Length == size);
        }
        catch (InvalidDataException)
        {
            return Task.FromResult(false);
        }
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

/// <summary>Two independent server-side signatures of an upload's bytes, and their count.</summary>
public readonly record struct PartSignatures(string Sha256, string Xxh128, long Length);
