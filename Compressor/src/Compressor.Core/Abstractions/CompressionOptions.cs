namespace Compressor.Abstractions;

/// <summary>
/// Settings for one compression call. Immutable; validate with <see cref="Validate"/> (codecs call it).
/// </summary>
/// <remarks>
/// Every value that changes the output bytes is either written into the stream header or derivable
/// from it, so the decoder never needs these options. That keeps the output deterministic and
/// self-describing.
/// </remarks>
public sealed record CompressionOptions
{
    /// <summary>Lowest accepted <see cref="Level"/>.</summary>
    public const int MinLevel = 1;

    /// <summary>Highest accepted <see cref="Level"/>.</summary>
    public const int MaxLevel = 9;

    /// <summary>Default options: level 6, 64 MiB memory budget, 1 MiB blocks, single-threaded.</summary>
    public static CompressionOptions Default { get; } = new();

    /// <summary>
    /// Speed/ratio trade-off, 1 (fastest) to 9 (smallest). Each codec maps it to its own parameters
    /// (chain depth, window size, parser, model size) and documents the mapping in ALGORITHMS.md.
    /// </summary>
    public int Level { get; init; } = 6;

    /// <summary>
    /// Upper bound on memory the encoder may allocate for one stream (windows, match finders, models).
    /// A codec that cannot work within it throws <see cref="ArgumentOutOfRangeException"/> instead of
    /// silently exceeding it. Default 64 MiB.
    /// </summary>
    public long MemoryBudgetBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Size of independent blocks used by the container. Default 1 MiB.</summary>
    public int BlockSize { get; init; } = 1024 * 1024;

    /// <summary>
    /// Maximum blocks compressed in parallel by the container. Peak memory is roughly
    /// this value × per-block memory, so it is bounded by <see cref="MemoryBudgetBytes"/>. Default 1.
    /// </summary>
    public int MaxDegreeOfParallelism { get; init; } = 1;

    /// <summary>Throws <see cref="ArgumentOutOfRangeException"/> when a value is outside its range.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(Level, MinLevel, nameof(Level));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Level, MaxLevel, nameof(Level));
        ArgumentOutOfRangeException.ThrowIfLessThan(MemoryBudgetBytes, 1L * 1024 * 1024, nameof(MemoryBudgetBytes));
        ArgumentOutOfRangeException.ThrowIfLessThan(BlockSize, 4 * 1024, nameof(BlockSize));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(BlockSize, 64 * 1024 * 1024, nameof(BlockSize));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxDegreeOfParallelism, 1, nameof(MaxDegreeOfParallelism));
    }
}
