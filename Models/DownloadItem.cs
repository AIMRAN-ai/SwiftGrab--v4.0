using System;
using System.Collections.Generic;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Plain data model representing a download. Contains only persistent/transferable state.
    /// All UI-specific presentation logic lives in <see cref="ViewModels.DownloadItemViewModel"/>.
    /// </summary>
    public class DownloadItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Url { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonIgnore]
        public System.Net.NetworkCredential? Credentials { get; set; }
        public DownloadKind Kind { get; set; }
        public string? FormatSelector { get; set; }
        public bool AudioOnly { get; set; }
        public bool NeedsVideoMetadata { get; set; }
        public string? TorrentDirectory { get; set; }
        public string? Validator { get; set; }
        public bool OverwriteExisting { get; set; }

        /// <summary>
        /// Whether the server supports resume/range requests.
        /// </summary>
        public bool SupportsResume { get; set; }

        /// <summary>
        /// Number of download segments for parallel downloading.
        /// </summary>
        public int SegmentCount { get; set; } = 8;

        /// <summary>
        /// Speed limit in KB/s (0 = unlimited).
        /// </summary>
        public int SpeedLimitKBps { get; set; }

        /// <summary>
        /// Error message if download failed.
        /// </summary>
        public string ErrorMessage { get; set; } = string.Empty;

        /// <summary>
        /// Contextual status detail (e.g. "Connecting to server...", "Downloading (3 segments)...").
        /// </summary>
        public string StatusDetail { get; set; } = string.Empty;

        /// <summary>
        /// Download category for organization.
        /// </summary>
        public string Category { get; set; } = "General";

        /// <summary>
        /// User description for the download.
        /// </summary>
        public string Description { get; set; } = string.Empty;

        public DateTime DateAdded { get; set; } = DateTime.Now;
        public long DownloadedBytes { get; set; }
        public long TotalBytes { get; set; }
        public DownloadStatus Status { get; set; } = DownloadStatus.Pending;

        /// <summary>
        /// Collection of download segments for segmented downloading.
        /// </summary>
        public List<DownloadSegment>? Segments { get; set; }

        /// <summary>
        /// Raw progress value (0–100).
        /// </summary>
        public double Progress => Status == DownloadStatus.Completed ? 100 :
            TotalBytes <= 0 ? 0 : Math.Clamp((double)DownloadedBytes / TotalBytes * 100, 0, 100);
    }

    public enum DownloadKind
    {
        Http, Video, Torrent
    }
}
