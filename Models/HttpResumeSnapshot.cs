using System.Collections.Generic;

namespace SwiftGrab.Models
{
    public class HttpResumeSnapshot
    {
        public string Id { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string SaveDirectory { get; set; } = string.Empty;
        public long TotalBytes { get; set; }
        public long DownloadedBytes { get; set; }
        public List<SegmentSnapshot>? Segments { get; set; }
    }

    public class SegmentSnapshot
    {
        public int Index { get; set; }
        public long Start { get; set; }
        public long End { get; set; }
        public long Downloaded { get; set; }
    }
}