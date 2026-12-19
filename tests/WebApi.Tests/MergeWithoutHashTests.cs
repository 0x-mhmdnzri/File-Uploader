using WebApi.Hashing;
using WebApi.Storages;
using Xunit;
using TestOptions = Microsoft.Extensions.Options.Options;

namespace WebApi.Tests;

/// <summary>Merging when the signatures are already known (computeHash: false), on both merge paths.</summary>
public sealed class MergeWithoutHashTests : IDisposable
{
    private const int ChunkSize = 1_500_000; // larger than the 1 MiB copy buffer, not a multiple of it
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"uploader-merge-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private FileSystemStorage Storage(bool singlePass) => new(TestOptions.Create(new StorageOptions
    {
        TempPath = Path.Combine(_root, "temp"),
        FinalPath = Path.Combine(_root, "final"),
        SinglePassMergeAndHash = singlePass
    }), new Sha256FileHasher());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Merge_without_hash_writes_the_original_bytes(bool singlePass)
    {
        using var storage = Storage(singlePass);
        var id = Guid.NewGuid();
        var data = new byte[2 * ChunkSize + 777];
        new Random(7).NextBytes(data);
        await storage.EnsureSessionDirectoriesAsync(id);
        for (var i = 0; i < 3; i++)
            await storage.SaveChunkAsync(id, i, new MemoryStream(data[(i * ChunkSize)..Math.Min(data.Length, (i + 1) * ChunkSize)]));

        var (path, sha) = await storage.MergeAsync(id, "a.bin", 3, data.Length, ChunkSize, computeHash: false);

        Assert.Equal(string.Empty, sha);
        Assert.Equal(data, await File.ReadAllBytesAsync(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Merge_without_hash_rejects_wrong_sized_parts_whose_total_is_right(bool singlePass)
    {
        using var storage = Storage(singlePass);
        var id = Guid.NewGuid();
        await storage.EnsureSessionDirectoriesAsync(id);
        await storage.SaveChunkAsync(id, 0, new MemoryStream(new byte[ChunkSize - 1]));
        await storage.SaveChunkAsync(id, 1, new MemoryStream(new byte[ChunkSize + 1]));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => storage.MergeAsync(id, "a.bin", 2, 2L * ChunkSize, ChunkSize, computeHash: false));
    }
}
