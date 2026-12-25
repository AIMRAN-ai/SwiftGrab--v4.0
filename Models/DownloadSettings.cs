namespace SwiftGrab.Models
{
    public class DownloadSettings
    {
        public string SaveDirectory { get; set; } = string.Empty;
        public int MaxConcurrentDownloads { get; set; } = 3;
        public int SegmentSizeKb { get; set; } = 1024;
        public bool OverwriteExisting { get; set; } = false;
    }
}
