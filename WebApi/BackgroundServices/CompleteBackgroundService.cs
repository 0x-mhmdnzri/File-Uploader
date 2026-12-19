using WebApi.Interfaces;
using WebApi.Services;
using WebApi.Storages;

namespace WebApi.BackgroundServices;

/// <summary>
/// Processes Complete jobs off the request path so clients get a fast 202
/// and can poll /status while merge + SHA-256 run (perf 1.4).
/// </summary>
public sealed class CompleteBackgroundService : BackgroundService
{
    private readonly ICompleteJobQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CompleteBackgroundService> _logger;

    public CompleteBackgroundService(
        ICompleteJobQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<CompleteBackgroundService> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(ProcessQueueAsync(stoppingToken), RecoverAsync(stoppingToken));

    private async Task RecoverAsync(CancellationToken ct)
    {
        await using var startupScope = _scopeFactory.CreateAsyncScope();
        if (startupScope.ServiceProvider.GetRequiredService<IFileStorage>() is not FileSystemStorage)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                await RecoverOnceAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not recover incomplete uploads");
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    /// <summary>
    /// One pass over uploads in Completing: left by a crash or a transient error, or waiting behind a long merge.
    /// The latter still have a queued job; using it keeps the signatures it carries instead of hashing again.
    /// </summary>
    internal async Task RecoverOnceAsync(CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var repo = scope.ServiceProvider.GetRequiredService<IUploadRepository>();
        foreach (var id in await repo.GetCompletingIdsAsync(ct))
        {
            await using var jobScope = _scopeFactory.CreateAsyncScope();
            var service = jobScope.ServiceProvider.GetRequiredService<IUploadService>();
            var job = _queue.FindQueued(id) ?? new CompleteJob(id, null, DateTimeOffset.UtcNow);
            await service.ProcessCompleteJobAsync(job, ct);
        }
    }

    private async Task ProcessQueueAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("CompleteBackgroundService started");

        await foreach (var job in _queue.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<IUploadService>();
                await service.ProcessCompleteJobAsync(job, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error processing complete job {UploadId}", job.UploadId);
            }
        }

        _logger.LogInformation("CompleteBackgroundService stopped");
    }
}
