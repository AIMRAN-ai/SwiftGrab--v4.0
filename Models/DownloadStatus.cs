namespace SwiftGrab.Models
{
    /// <summary>
    /// Represents the status of a download operation.
    /// </summary>
    public enum DownloadStatus
    {
        Pending,
        Downloading,
        Paused,
        Completed,
        Failed,
        Canceled
    }
}
