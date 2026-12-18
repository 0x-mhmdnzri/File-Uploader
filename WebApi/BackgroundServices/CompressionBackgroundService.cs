using Microsoft.Extensions.Options;
using WebApi.Interfaces;
using WebApi.Storages;

namespace WebApi.BackgroundServices;

/// <summary>
/// In-process worker that compresses stored uploads into <c>.cmpz</c> (FileSystem storage).
/// <para>
/// Every <see cref="StorageCompressionOptions.SweepIntervalSeconds"/> it takes the oldest Completed uploads
/// whose file is still plain, writes <c>{file}.cmpz</c>, decodes it again to verify length and SHA-256,
/// then repoints every row that uses the file (originals and duplicates) in one update. The plain file is
/// deleted on a later pass, once the grace period has passed and no row names it, so downloads that
/// already read the old name still find it. Each step is safe to repeat after a crash.
/// </para>
/// Several instances may run against one shared volume: a per-file lock ensures one compresses a file.
/// </summary>
public sealed class CompressionBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IFileStorage _storage;
    private readonly StorageCompressionOptions _options;
    private readonly ILogger<CompressionBackgroundService> _logger;

    // Files that failed verification or are missing: skipped until restart instead of retried every pass.
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);

    public CompressionBackgroundService(
        IServiceScopeFactory scopeFactory,
        IFileStorage storage,
        IOptions<StorageOptions> options,
        ILogger<CompressionBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _storage = storage;
        _options = options.Value.Compression;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_storage is not FileSystemStorage || !_options.Enabled || !_options.Background)
        {
            _logger.LogInformation("Background compression worker disabled");
            return;
        }

        _logger.LogInformation("Background compression worker started (every {Seconds}s)", _options.SweepIntervalSeconds);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _options.SweepIntervalSeconds)));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Compression pass failed; retrying next interval");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>One pass: compress up to BatchSize files, then delete superseded plain files. Returns files compressed.</summary>
    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (_storage is not FileSystemStorage fs)
            return 0;

        await using var scope = _scopeFactory.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IUploadRepository>();

        var compressed = 0;
        var candidates = await repo.GetUncompressedCompletedAsync(Math.Max(1, _options.BatchSize), ct);
        foreach (var session in candidates.DistinctBy(s => s.FinalFileName))
        {
            var oldName = session.FinalFileName!;
            if (_failed.Contains(oldName))
                continue;

            // Lock on the upload that owns the file, so two nodes never compress the same file.
            using var lease = fs.TryAcquireWriteLock(session.DuplicateOfId ?? session.Id, chunkIndex: -2);
            if (lease is null)
                continue;

            string? newName;
            try
            {
                newName = await fs.CompressExistingFinalFileAsync(oldName, session.TotalSize, session.Checksum, ct);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                _failed.Add(oldName);
                _logger.LogError(ex, "Could not compress {File} (upload {UploadId}); it stays uncompressed", oldName, session.Id);
                continue;
            }

            if (newName is null)
            {
                _failed.Add(oldName);
                _logger.LogWarning("Stored file {File} of upload {UploadId} is missing; not compressed", oldName, session.Id);
                continue;
            }

            var rows = await repo.ReplaceFinalFileNameAsync(oldName, newName, ct);
            compressed++;
            _logger.LogInformation(
                "Compressed {File} → {NewFile} ({Rows} upload rows repointed)", oldName, newName, rows);
        }

        // Plain files replaced at least the grace period ago and no longer named by any row.
        foreach (var plain in fs.FindSupersededFinalFiles(TimeSpan.FromSeconds(Math.Max(0, _options.SupersededGraceSeconds))))
        {
            if (await repo.IsFinalFileReferencedAsync(plain, ct))
                continue;
            if (fs.TryDeleteFinalFile(plain))
                _logger.LogInformation("Deleted superseded plain file {File}", plain);
        }

        fs.DeleteStalePendingFiles(TimeSpan.FromHours(6));
        return compressed;
    }
}
