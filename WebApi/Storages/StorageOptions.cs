namespace WebApi.Storages;

public class StorageOptions
{
    public const string SectionName = "StorageOptions";

    public string Provider { get; set; } = "FileSystem";

    public string TempPath { get; set; } = "temp";
    public string FinalPath { get; set; } = "uploads";

    public int PendingTtlHours { get; set; } = 24;
    public int CleanupIntervalMinutes { get; set; } = 60;

    public long MaxFileSizeBytes { get; set; } = 20L * 1024 * 1024 * 1024;
    public int MaxChunkSizeBytes { get; set; } = 32 * 1024 * 1024;

    public string[] AllowedExtensions { get; set; } = [];

    public string[] BlockedExtensions { get; set; } =
    [
        "exe", "bat", "cmd", "com", "msi", "scr", "ps1", "vbs", "js", "jar", "dll", "sh"
    ];

    public int MaxPendingSessionsPerIp { get; set; } = 5;

    public long MaxTotalStoredBytes { get; set; } = 200L * 1024 * 1024 * 1024;
    public long MaxStoredBytesPerIp { get; set; } = 50L * 1024 * 1024 * 1024;

    /// <summary>
    /// Max concurrent disk operations (chunk writes, merge reads/writes, verify).
    /// Default 8 is conservative for shared/NFS volumes.
    /// On local NVMe you can safely raise to 16–32 (or ProcessorCount * 2).
    /// Set to 0 to auto-pick Clamp(ProcessorCount, 2, 16).
    /// </summary>
    public int MaxConcurrentDiskIo { get; set; } = 8;

    /// <summary>
    /// Degree of parallelism used by the parallel merge path (when SinglePassMergeAndHash = false).
    /// Also influences verify parallelism. Raise on fast local storage.
    /// </summary>
    public int MergeParallelism { get; set; } = 4;

    public bool SinglePassMergeAndHash { get; set; } = true;

    /// <summary>
    /// When true (default), complete always computes full-file SHA-256 on the server.
    /// This is the production integrity guarantee — content is never accepted as Completed
    /// without a server-side digest.
    /// <para>
    /// Set to <c>false</c> only in lab / StorageBench scenarios to skip the digest for
    /// pure throughput measurement. Never disable in multi-instance production:
    /// bit-flips and truncated parts would be silently accepted.
    /// </para>
    /// When false, a digest is still computed if the client supplied a checksum
    /// (so client/server cross-check remains available).
    /// </summary>
    public bool AlwaysComputeFullChecksum { get; set; } = true;

    /// <summary>
    /// When true (default) and client sends SHA-256 at initiate, return existing Completed
    /// session if checksum + size match and the final object still exists on the shared store.
    /// Also enables sample-fingerprint dedupe for large files.
    /// </summary>
    public bool DeduplicateByContent { get; set; } = true;

    /// <summary>
    /// Bytes sampled from head and tail for content fingerprint (default 1 MiB each).
    /// Enables dedupe for multi-GB files without a full client SHA-256.
    /// </summary>
    public int ContentSampleBytes { get; set; } = 1 * 1024 * 1024;

    /// <summary>
    /// Server-side duplicate detection at complete time (FileSystem storage). The server hashes the
    /// received parts with two independent functions, SHA-256 and XXH128. When a Completed upload has the
    /// same size and both digests, and its final file still exists, the new upload is completed as a
    /// pointer to it: nothing is written and the response carries the existing upload id.
    /// Unlike <see cref="DeduplicateByContent"/>, this never trusts a client-supplied hash.
    /// </summary>
    public bool DeduplicateOnComplete { get; set; } = true;

    /// <summary>
    /// Uploads up to this size are hashed inside the complete request, so a duplicate gets
    /// <c>200 Completed</c> with <c>existingUploadId</c> at once. Larger uploads return 202 and the
    /// background job does the same check (poll status for <c>duplicateOf</c>). 0 disables the inline path.
    /// </summary>
    public long InlineDedupMaxBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>How final files are compressed at rest (FileSystem storage only).</summary>
    public StorageCompressionOptions Compression { get; set; } = new();

    public bool RequireChunkCrc32 { get; set; } = false;
    public bool RequireChunkSha256 { get; set; } = false;

    public int SessionCacheTtlSeconds { get; set; } = 30;

    public string Hasher { get; set; } = "Hardware";
}

/// <summary>
/// At-rest compression with Compressor.Core's <c>.cmpz</c> container. Each block is independent, so
/// Range requests decode only the blocks they touch.
/// </summary>
public class StorageCompressionOptions
{
    /// <summary>Compress stored uploads. When false, nothing is compressed (existing .cmpz files are still served).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// true (default): <c>complete</c> stores the plain file and the in-process
    /// <c>CompressionBackgroundService</c> compresses it afterwards (and any older uncompressed file), so
    /// completion latency does not include compression. false: compress while merging, inside the complete job.
    /// </summary>
    public bool Background { get; set; } = true;

    /// <summary>How often the background worker looks for uncompressed files.</summary>
    public int SweepIntervalSeconds { get; set; } = 10;

    /// <summary>Files compressed per worker pass (the rest wait for the next pass).</summary>
    public int BatchSize { get; set; } = 16;

    /// <summary>
    /// The plain file is deleted this long after its .cmpz replaced it, so downloads that already
    /// read the old name can still open it.
    /// </summary>
    public int SupersededGraceSeconds { get; set; } = 120;

    /// <summary>
    /// Background compression waits while an upload is being completed, at most this long per file
    /// (so steady completions delay compression but cannot stop it). 0 = never wait.
    /// </summary>
    public int MaxPauseSeconds { get; set; } = 30;

    /// <summary>"auto" (skip JPEG/ZIP/video and random data, DEFLATE the rest) or a codec name.</summary>
    public string Codec { get; set; } = "auto";

    /// <summary>1 (fastest, default) .. 9 (smallest). Level 6 was measured about 4x slower for about 10% smaller output on text.</summary>
    public int Level { get; set; } = 1;

    /// <summary>
    /// Uploads larger than this use <see cref="LargeFileLevel"/> instead of <see cref="Level"/>, so a
    /// multi-GB upload does not hold a core for minutes. 0 disables the switch.
    /// </summary>
    public long LargeFileThresholdBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>Level for uploads above <see cref="LargeFileThresholdBytes"/> (1 = fastest).</summary>
    public int LargeFileLevel { get; set; } = 1;

    /// <summary>Raw bytes per block: the unit of random access (4 KiB .. 64 MiB).</summary>
    public int BlockSizeBytes { get; set; } = 1024 * 1024;

    /// <summary>Blocks compressed in parallel per upload. Memory ≈ 2 × this × BlockSizeBytes.</summary>
    public int MaxDegreeOfParallelism { get; set; } = 1;
}
