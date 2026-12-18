namespace Compressor.Abstractions;

/// <summary>Why a decoder rejected its input.</summary>
public enum DecodeFailure
{
    /// <summary>The stream is malformed: truncated, bit-flipped, failed a checksum, or structurally impossible.</summary>
    Corrupt,

    /// <summary>Decoding would exceed a <see cref="DecompressionLimits"/> value (decompression-bomb defense).</summary>
    LimitExceeded,
}

/// <summary>
/// Creates and classifies the exceptions decoders throw. Every untrusted-input failure is an
/// <see cref="InvalidDataException"/> (never an index, overflow or null-reference exception).
/// <see cref="InvalidDataException"/> is sealed, so the failure kind travels in
/// <see cref="Exception.Data"/> instead of a subclass.
/// </summary>
public static class DecodeErrors
{
    private const string Key = "Compressor.DecodeFailure";

    /// <summary>An exception for a malformed stream.</summary>
    public static InvalidDataException Corrupt(string message) => Create(DecodeFailure.Corrupt, message);

    /// <summary>An exception for a stream that would exceed a decompression limit.</summary>
    public static InvalidDataException LimitExceeded(string message) => Create(DecodeFailure.LimitExceeded, message);

    /// <summary>
    /// The failure kind of an exception created here. Other <see cref="InvalidDataException"/>s
    /// (e.g. from a wrapped stream) are reported as <see cref="DecodeFailure.Corrupt"/>.
    /// </summary>
    public static DecodeFailure GetFailure(InvalidDataException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return exception.Data[Key] is DecodeFailure kind ? kind : DecodeFailure.Corrupt;
    }

    private static InvalidDataException Create(DecodeFailure kind, string message)
    {
        var ex = new InvalidDataException(message);
        ex.Data[Key] = kind;
        return ex;
    }
}
