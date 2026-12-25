using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Represents a video download item with extended video-specific properties.
    /// </summary>
    public class VideoDownloadItem : ObservableObject
    {
        private string _title = string.Empty;
        private string _url = string.Empty;
        private string _thumbnailUrl = string.Empty;
        private double _durationSeconds;
        private string _author = string.Empty;
        private string _platform = string.Empty;
        private VideoFormat? _selectedFormat;
        private VideoDownloadStatus _status = VideoDownloadStatus.Pending;
        private double _progress;
        private long _downloadedBytes;
        private long _totalBytes;
        private double _speedBytesPerSec;
        private string _statusMessage = string.Empty;
        private bool _isMerging;

        /// <summary>
        /// Unique identifier.
        /// </summary>
        public string Id { get; init; } = Guid.NewGuid().ToString();

        /// <summary>
        /// Video title.
        /// </summary>
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        /// <summary>
        /// Original page URL.
        /// </summary>
        public string Url
        {
            get => _url;
            set => SetProperty(ref _url, value);
        }

        /// <summary>
        /// Thumbnail URL.
        /// </summary>
        public string ThumbnailUrl
        {
            get => _thumbnailUrl;
            set => SetProperty(ref _thumbnailUrl, value);
        }

        /// <summary>
        /// Video duration in seconds.
        /// </summary>
        public double DurationSeconds
        {
            get => _durationSeconds;
            set
            {
                if (SetProperty(ref _durationSeconds, value))
                {
                    OnPropertyChanged(nameof(Duration));
                }
            }
        }

        /// <summary>
        /// Formatted duration string.
        /// </summary>
        public string Duration => TimeSpan.FromSeconds(DurationSeconds).ToString(@"hh\:mm\:ss");

        /// <summary>
        /// Video author/channel.
        /// </summary>
        public string Author
        {
            get => _author;
            set => SetProperty(ref _author, value);
        }

        /// <summary>
        /// Source platform (youtube, vimeo, etc.).
        /// </summary>
        public string Platform
        {
            get => _platform;
            set => SetProperty(ref _platform, value);
        }

        /// <summary>
        /// Selected format for download.
        /// </summary>
        public VideoFormat? SelectedFormat
        {
            get => _selectedFormat;
            set
            {
                if (SetProperty(ref _selectedFormat, value))
                {
                    OnPropertyChanged(nameof(QualityLabel));
                    OnPropertyChanged(nameof(EstimatedFileSize));
                }
            }
        }

        /// <summary>
        /// Quality label of selected format.
        /// </summary>
        public string QualityLabel => SelectedFormat?.QualityLabel ?? "Unknown";

        /// <summary>
        /// Estimated file size based on selected format.
        /// </summary>
        public string EstimatedFileSize
        {
            get
            {
                var size = SelectedFormat?.FileSize;
                if (!size.HasValue || size.Value == 0) return "Unknown";
                return FormatFileSize(size.Value);
            }
        }

        /// <summary>
        /// Download status.
        /// </summary>
        public VideoDownloadStatus Status
        {
            get => _status;
            set
            {
                if (SetProperty(ref _status, value))
                {
                    OnPropertyChanged(nameof(IsDownloading));
                    OnPropertyChanged(nameof(CanStart));
                    OnPropertyChanged(nameof(CanPause));
                    OnPropertyChanged(nameof(CanCancel));
                }
            }
        }

        /// <summary>
        /// Download progress (0-100).
        /// </summary>
        public double Progress
        {
            get => _progress;
            set => SetProperty(ref _progress, value);
        }

        /// <summary>
        /// Downloaded bytes.
        /// </summary>
        public long DownloadedBytes
        {
            get => _downloadedBytes;
            set
            {
                if (SetProperty(ref _downloadedBytes, value))
                {
                    OnPropertyChanged(nameof(DownloadedDisplay));
                }
            }
        }

        /// <summary>
        /// Total bytes.
        /// </summary>
        public long TotalBytes
        {
            get => _totalBytes;
            set
            {
                if (SetProperty(ref _totalBytes, value))
                {
                    OnPropertyChanged(nameof(TotalDisplay));
                }
            }
        }

        /// <summary>
        /// Current download speed in bytes per second.
        /// </summary>
        public double SpeedBytesPerSec
        {
            get => _speedBytesPerSec;
            set
            {
                if (SetProperty(ref _speedBytesPerSec, value))
                {
                    OnPropertyChanged(nameof(SpeedDisplay));
                }
            }
        }

        /// <summary>
        /// Status message for display.
        /// </summary>
        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        /// <summary>
        /// Whether video and audio are being merged.
        /// </summary>
        public bool IsMerging
        {
            get => _isMerging;
            set => SetProperty(ref _isMerging, value);
        }

        /// <summary>
        /// Output file path.
        /// </summary>
        public string OutputPath { get; set; } = string.Empty;

        /// <summary>
        /// Available formats for this video.
        /// </summary>
        public List<VideoFormat> AvailableFormats { get; set; } = new();

        /// <summary>
        /// Full video information.
        /// </summary>
        public VideoInfo? VideoInfo { get; set; }

        // Computed properties for UI
        public bool IsDownloading => Status == VideoDownloadStatus.Downloading || Status == VideoDownloadStatus.Merging;
        public bool CanStart => Status == VideoDownloadStatus.Pending || Status == VideoDownloadStatus.Paused || Status == VideoDownloadStatus.Failed;
        public bool CanPause => Status == VideoDownloadStatus.Downloading;
        public bool CanCancel => Status == VideoDownloadStatus.Downloading || Status == VideoDownloadStatus.Merging || Status == VideoDownloadStatus.Paused;

        public string DownloadedDisplay => FormatFileSize(DownloadedBytes);
        public string TotalDisplay => FormatFileSize(TotalBytes);
        public string SpeedDisplay => $"{FormatFileSize((long)SpeedBytesPerSec)}/s";

        /// <summary>
        /// Estimated time remaining.
        /// </summary>
        public string EtaDisplay
        {
            get
            {
                if (SpeedBytesPerSec <= 0 || TotalBytes <= 0) return "--:--";
                var remainingBytes = TotalBytes - DownloadedBytes;
                var seconds = remainingBytes / SpeedBytesPerSec;
                var ts = TimeSpan.FromSeconds(seconds);
                return ts.TotalHours >= 1 
                    ? ts.ToString(@"h\:mm\:ss") 
                    : ts.ToString(@"mm\:ss");
            }
        }

        /// <summary>
        /// Progress percentage text.
        /// </summary>
        public string ProgressText => $"{Progress:F1}%";

        /// <summary>
        /// Status icon for display.
        /// </summary>
        public string StatusIcon => Status switch
        {
            VideoDownloadStatus.Pending => "⏳",
            VideoDownloadStatus.Extracting => "🔍",
            VideoDownloadStatus.Downloading => "⬇️",
            VideoDownloadStatus.Merging => "🔀",
            VideoDownloadStatus.Converting => "🔄",
            VideoDownloadStatus.Completed => "✅",
            VideoDownloadStatus.Failed => "❌",
            VideoDownloadStatus.Cancelled => "🚫",
            VideoDownloadStatus.Paused => "⏸️",
            _ => "❓"
        };

        /// <summary>
        /// Creates a VideoDownloadItem from VideoInfo.
        /// </summary>
        public static VideoDownloadItem FromVideoInfo(VideoInfo info, VideoFormat? selectedFormat = null)
        {
            return new VideoDownloadItem
            {
                Title = info.Title,
                Url = info.PageUrl,
                ThumbnailUrl = info.ThumbnailUrl ?? string.Empty,
                DurationSeconds = info.DurationSeconds,
                Author = info.Author ?? string.Empty,
                Platform = info.Platform,
                VideoInfo = info,
                AvailableFormats = info.Formats,
                SelectedFormat = selectedFormat ?? info.GetBestCombinedFormat() ?? info.GetBestVideoFormat(),
                TotalBytes = selectedFormat?.FileSize ?? 0
            };
        }

        private static string FormatFileSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            double size = bytes;
            int order = 0;
            while (size >= 1024 && order < sizes.Length - 1)
            {
                order++;
                size /= 1024;
            }
            return $"{size:0.##} {sizes[order]}";
        }
    }

    /// <summary>
    /// Video download status enumeration.
    /// </summary>
    public enum VideoDownloadStatus
    {
        Pending,
        Extracting,
        Downloading,
        Merging,
        Converting,
        Completed,
        Failed,
        Cancelled,
        Paused
    }
}
