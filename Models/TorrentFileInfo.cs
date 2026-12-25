using CommunityToolkit.Mvvm.ComponentModel;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Represents a single file within a torrent.
    /// </summary>
    public class TorrentFileInfo : ObservableObject
    {
        private bool _isSelected = true;
        private TorrentFilePriority _priority = TorrentFilePriority.Normal;
        private double _progress;
        private long _downloadedBytes;

        /// <summary>
        /// Index of this file in the torrent.
        /// </summary>
        public int Index { get; set; }

        /// <summary>
        /// Relative path of the file within the torrent.
        /// </summary>
        public string Path { get; set; } = string.Empty;

        /// <summary>
        /// File name only (without path).
        /// </summary>
        public string FileName => System.IO.Path.GetFileName(Path);

        /// <summary>
        /// File extension.
        /// </summary>
        public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();

        /// <summary>
        /// File size in bytes.
        /// </summary>
        public long Size { get; set; }

        /// <summary>
        /// Formatted file size.
        /// </summary>
        public string SizeFormatted => FormatFileSize(Size);

        /// <summary>
        /// Starting piece index.
        /// </summary>
        public int StartPieceIndex { get; set; }

        /// <summary>
        /// Ending piece index.
        /// </summary>
        public int EndPieceIndex { get; set; }

        /// <summary>
        /// Whether this file is selected for download.
        /// </summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        /// <summary>
        /// Download priority for this file.
        /// </summary>
        public TorrentFilePriority Priority
        {
            get => _priority;
            set => SetProperty(ref _priority, value);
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
        /// Bytes downloaded for this file.
        /// </summary>
        public long DownloadedBytes
        {
            get => _downloadedBytes;
            set
            {
                if (SetProperty(ref _downloadedBytes, value))
                {
                    OnPropertyChanged(nameof(DownloadedFormatted));
                    Progress = Size > 0 ? (double)value / Size * 100 : 0;
                }
            }
        }

        /// <summary>
        /// Formatted downloaded bytes.
        /// </summary>
        public string DownloadedFormatted => FormatFileSize(DownloadedBytes);

        /// <summary>
        /// Whether download is complete for this file.
        /// </summary>
        public bool IsComplete => DownloadedBytes >= Size;

        /// <summary>
        /// File type category based on extension.
        /// </summary>
        public TorrentFileType FileType
        {
            get
            {
                var ext = Extension.ToLowerInvariant();
                return ext switch
                {
                    "mp4" or "mkv" or "avi" or "mov" or "wmv" or "flv" or "webm" or "m4v" => TorrentFileType.Video,
                    "mp3" or "flac" or "wav" or "aac" or "ogg" or "wma" or "m4a" => TorrentFileType.Audio,
                    "jpg" or "jpeg" or "png" or "gif" or "bmp" or "webp" or "svg" => TorrentFileType.Image,
                    "zip" or "rar" or "7z" or "tar" or "gz" or "bz2" => TorrentFileType.Archive,
                    "exe" or "msi" or "dmg" or "pkg" or "deb" or "rpm" => TorrentFileType.Executable,
                    "pdf" or "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "txt" => TorrentFileType.Document,
                    "iso" or "img" or "bin" => TorrentFileType.DiskImage,
                    _ => TorrentFileType.Other
                };
            }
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
    /// File download priority.
    /// </summary>
    public enum TorrentFilePriority
    {
        DoNotDownload = 0,
        Low = 1,
        Normal = 4,
        High = 7
    }

    /// <summary>
    /// File type categories.
    /// </summary>
    public enum TorrentFileType
    {
        Other,
        Video,
        Audio,
        Image,
        Archive,
        Executable,
        Document,
        DiskImage
    }
}
