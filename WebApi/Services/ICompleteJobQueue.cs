namespace WebApi.Services;

public interface ICompleteJobQueue
{
    ValueTask EnqueueAsync(CompleteJob job, CancellationToken ct = default);
    IAsyncEnumerable<CompleteJob> ReadAllAsync(CancellationToken ct);

    /// <summary>The job of an upload that is waiting here or being processed by the reader; otherwise null.</summary>
    CompleteJob? FindQueued(Guid uploadId);
}
