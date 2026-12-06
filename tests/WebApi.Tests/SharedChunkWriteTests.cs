using TestOptions = Microsoft.Extensions.Options.Options;
using WebApi.Hashing;
using WebApi.Storages;
using Xunit;

namespace WebApi.Tests;

public sealed class SharedChunkWriteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"uploader-tests-{Guid.NewGuid():N}");

    private FileSystemStorage CreateStorage() => new(TestOptions.Create(new StorageOptions
    {
        TempPath = Path.Combine(_root, "parts"),
        FinalPath = Path.Combine(_root, "final")
    }), new Sha256FileHasher());

    [Fact]
    public async Task CompetingWriterWaitsAndOnlyValidatedBytesArePublished()
    {
        using var a = CreateStorage();
        using var b = CreateStorage();
        var id = Guid.NewGuid();
        await a.EnsureSessionDirectoriesAsync(id);
        var validating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var first = Task.Run(() => a.PublishChunkAsync(id, 0, new MemoryStream([1]), 1, () =>
        {
            validating.SetResult();
            release.Wait(timeout.Token);
        }, timeout.Token));

        try
        {
            await validating.Task.WaitAsync(timeout.Token);
            Assert.False(await b.ChunkExistsAsync(id, 0));
            Assert.Empty(await b.GetExistingChunkIndexesAsync(id));

            var duplicate = b.PublishChunkAsync(id, 0, new MemoryStream([9]), 1,
                () => throw new InvalidOperationException("Duplicate started writing"), timeout.Token);
            Assert.False(duplicate.IsCompleted);

            release.Set();
            Assert.True(await first);
            Assert.False(await duplicate);
            var folder = await b.GetTempFolderAsync(id);
            Assert.Equal(new byte[] { 1 }, await File.ReadAllBytesAsync(Path.Combine(folder, "part", "0")));
        }
        finally
        {
            release.Set();
            await first;
        }
    }

    [Fact]
    public async Task InvalidOrCanceledWriteLeavesTheChunkAvailableForRetry()
    {
        using var storage = CreateStorage();
        var id = Guid.NewGuid();
        await storage.EnsureSessionDirectoriesAsync(id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.PublishChunkAsync(id, 0,
            new MemoryStream([1]), 2, () => { }, default));
        Assert.False(await storage.ChunkExistsAsync(id, 0));

        using var canceled = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => storage.PublishChunkAsync(id, 0,
            new MemoryStream([1, 2]), 2, canceled.Cancel, canceled.Token));
        Assert.False(await storage.ChunkExistsAsync(id, 0));

        Assert.True(await storage.PublishChunkAsync(id, 0, new MemoryStream([2, 3]), 2, () => { }, default));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
