namespace WebApi.Domain;

/// <summary>
/// The columns HTTP validators need (ETag, Last-Modified, Content-Length, status header).
/// HEAD and conditional GET read this projection instead of the whole session row.
/// </summary>
public sealed record UploadSessionHead(
    UploadStatus Status,
    int Version,
    long TotalSize,
    string? FinalFileName,
    string? Checksum,
    DateTime? CompletedAt,
    DateTime ExpiresAt)
{
    public bool IsExpired() =>
        Status is UploadStatus.Pending or UploadStatus.Completing && DateTime.UtcNow >= ExpiresAt;

    public static UploadSessionHead From(UploadSession s) =>
        new(s.Status, s.Version, s.TotalSize, s.FinalFileName, s.Checksum, s.CompletedAt, s.ExpiresAt);
}
