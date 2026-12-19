namespace WebApi.Domain;

public sealed class CompleteResult
{
    public bool AcceptedForBackground { get; init; }
    public string? FinalPath { get; init; }
    public string Status { get; init; } = "Completing";

    /// <summary>
    /// Set when the content was already stored: the upload that owns the stored file. Nothing new was
    /// written for this upload.
    /// </summary>
    public Guid? ExistingUploadId { get; init; }

    public static CompleteResult Background() => new()
    {
        AcceptedForBackground = true,
        Status = "Completing"
    };

    public static CompleteResult Done(string path, Guid? existingUploadId = null) => new()
    {
        AcceptedForBackground = false,
        FinalPath = path,
        Status = "Completed",
        ExistingUploadId = existingUploadId
    };
}
