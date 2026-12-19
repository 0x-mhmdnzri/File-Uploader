namespace Compressor.Abstractions;

/// <summary>
/// Hard limits a decoder enforces while reading untrusted input. They are the defense against
/// decompression bombs: a decoder checks them before it allocates or writes, and throws
/// an <see cref="InvalidDataException"/> (<see cref="DecodeFailure.LimitExceeded"/>) as soon as one would be crossed.
/// </summary>
public sealed record DecompressionLimits
{
    /// <summary>Default limits: 4 GiB of output, 64 MiB of decoder memory.</summary>
    public static DecompressionLimits Default { get; } = new();

    /// <summary>
    /// Maximum number of bytes the decoder may write. Callers that know the original size (for
    /// example from upload metadata) should pass exactly that. Default 4 GiB.
    /// </summary>
    public long MaxOutputBytes { get; init; } = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Maximum memory the decoder may allocate for windows, tables and models, as declared by the
    /// stream header. A header that asks for more is rejected before anything is allocated.
    /// Default 64 MiB.
    /// </summary>
    public long MaxMemoryBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Throws <see cref="ArgumentOutOfRangeException"/> when a value is outside its range.</summary>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxOutputBytes, nameof(MaxOutputBytes));
        ArgumentOutOfRangeException.ThrowIfNegative(MaxMemoryBytes, nameof(MaxMemoryBytes));
    }
}
