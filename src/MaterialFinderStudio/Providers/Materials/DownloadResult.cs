namespace MaterialFinderStudio.Providers.Materials;

public sealed record DownloadResult(
    bool IsSuccess,
    string? LocalPath,
    string? ErrorMessage,
    long? FileSizeBytes = null,
    string? ContentType = null)
{
    public static DownloadResult Success(string localPath, long? fileSizeBytes = null, string? contentType = null)
        => new(true, localPath, null, fileSizeBytes, contentType);

    public static DownloadResult Failure(string errorMessage)
        => new(false, null, errorMessage);
}

