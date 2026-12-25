using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Represents an active torrent download with real-time statistics.
    /// </summary>
    public class TorrentDownloadItem : ObservableObject
    {
        private string _name = string.Empty;
        private TorrentDownloadStatus _status = TorrentDownloadStatus.Stopped;
        private double _progress;
        private long _downloadedBytes;
        private long _uploadedBytes;
        private long _totalBytes;
        private double _downloadSpeed;
        private double _uploadSpeed;
        private int _seeds;
        private int _peers;
        private int _connectedSeeds;
        private int _connectedPeers;
        private double _ratio;
        private TimeSpan _eta;
        private string _statusMessage = string.Empty;
        private bool _isSequential;

        /// <summary>
        /// Unique identifier for this download.
        /// </summary>
        public string Id { get; init; } = Guid.NewGuid().ToString();

        /// <summary>
        /// Info hash of the torrent.
        /// </summary>
        public string InfoHash { get; set; } = string.Empty;

        /// <summary>
        /// Torrent name.
        /// </summary>
        public string Name
        {
            get => _name;
            set => SetProperty(ref _name, value);
        }

        /// <summary>
        /// Download status.
        /// </summary>
        public TorrentDownloadStatus Status
        {
            get => _status;
            set
            {
                if (SetProperty(ref _status, value))
                {
                    OnPropertyChanged(nameof(IsActive));
                    OnPropertyChanged(nameof(CanStart));
                    OnPropertyChanged(nameof(CanPause));
                    OnPropertyChanged(nameof(CanStop));
                    OnPropertyChanged(nameof(StatusText));
                }
            }
        }

        /// <summary>
        /// Download progress (0-100).
        /// </summary>
        public double Progress
        {
            get => _progress;
            set => SetProperty(ref _progress, Math.Round(value, 2));
        }

        /// <summary>
        /// Total bytes downloaded.
        /// </summary>
        public long DownloadedBytes
        {
            get => _downloadedBytes;
            set
            {
                if (SetProperty(ref _downloadedBytes, value))
                {
                    OnPropertyChanged(nameof(DownloadedFormatted));
                    UpdateProgress();
                    UpdateRatio();
                }
            }
        }

        /// <summary>
        /// Total bytes uploaded.
        /// </summary>
        public long UploadedBytes
        {
            get => _uploadedBytes;
            set
            {
                if (SetProperty(ref _uploadedBytes, value))
                {
                    OnPropertyChanged(nameof(UploadedFormatted));
                    UpdateRatio();
                }
            }
        }

        /// <summary>
        /// Total size of selected files.
        /// </summary>
        public long TotalBytes
        {
            get => _totalBytes;
            set
            {
                if (SetProperty(ref _totalBytes, value))
                {
                    OnPropertyChanged(nameof(TotalFormatted));
                    UpdateProgress();
                }
            }
        }

        /// <summary>
        /// Current download speed in bytes per second.
        /// </summary>
        public double DownloadSpeed
        {
            get => _downloadSpeed;
            set
            {
                if (SetProperty(ref _downloadSpeed, value))
                {
                    OnPropertyChanged(nameof(DownloadSpeedFormatted));
                    UpdateEta();
                }
            }
        }

        /// <summary>
        /// Current upload speed in bytes per second.
        /// </summary>
        public double UploadSpeed
        {
            get => _uploadSpeed;
            set
            {
                if (SetProperty(ref _uploadSpeed, value))
                {
                    OnPropertyChanged(nameof(UploadSpeedFormatted));
                }
            }
        }

        /// <summary>
        /// Total seeds available.
        /// </summary>
        public int Seeds
        {
            get => _seeds;
            set => SetProperty(ref _seeds, value);
        }

        /// <summary>
        /// Total peers available.
        /// </summary>
        public int Peers
        {
            get => _peers;
            set => SetProperty(ref _peers, value);
        }

        /// <summary>
        /// Currently connected seeds.
        /// </summary>
        public int ConnectedSeeds
        {
            get => _connectedSeeds;
            set
            {
                if (SetProperty(ref _connectedSeeds, value))
                {
                    OnPropertyChanged(nameof(SeedsDisplay));
                }
            }
        }

        /// <summary>
        /// Currently connected peers.
        /// </summary>
        public int ConnectedPeers
        {
            get => _connectedPeers;
            set
            {
                if (SetProperty(ref _connectedPeers, value))
                {
                    OnPropertyChanged(nameof(PeersDisplay));
                }
            }
        }

        /// <summary>
        /// Upload/download ratio.
        /// </summary>
        public double Ratio
        {
            get => _ratio;
            set => SetProperty(ref _ratio, Math.Round(value, 3));
        }

        /// <summary>
        /// Estimated time to completion.
        /// </summary>
        public TimeSpan Eta
        {
            get => _eta;
            set
            {
                if (SetProperty(ref _eta, value))
                {
                    OnPropertyChanged(nameof(EtaFormatted));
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
        /// Whether to download pieces sequentially (for streaming).
        /// </summary>
        public bool IsSequential
        {
            get => _isSequential;
            set => SetProperty(ref _isSequential, value);
        }

        /// <summary>
        /// Save path for downloaded files.
        /// </summary>
        public string SavePath { get; set; } = string.Empty;

        /// <summary>
        /// Full torrent information.
        /// </summary>
        public TorrentInfo? TorrentInfo { get; set; }

        /// <summary>
        /// List of files in this torrent.
        /// </summary>
        public List<TorrentFileInfo> Files { get; set; } = new();

        /// <summary>
        /// List of active tracker URLs.
        /// </summary>
        public List<string> Trackers { get; set; } = new();

        /// <summary>
        /// Original magnet link if added via magnet (optional, for resume).
        /// </summary>
        public string? MagnetLink { get; set; }

        /// <summary>
        /// Original .torrent file path if added via file (optional, for resume).
        /// </summary>
        public string? TorrentFilePath { get; set; }

        /// <summary>
        /// Date/time when download was added.
        /// </summary>
        public DateTime AddedDate { get; set; } = DateTime.Now;

        /// <summary>
        /// Date/time when download completed.
        /// </summary>
        public DateTime? CompletedDate { get; set; }

        // Computed display properties
        public string DownloadedFormatted => FormatFileSize(DownloadedBytes);
        public string UploadedFormatted => FormatFileSize(UploadedBytes);
        public string TotalFormatted => FormatFileSize(TotalBytes);
        public string DownloadSpeedFormatted => $"{FormatFileSize((long)DownloadSpeed)}/s";
        public string UploadSpeedFormatted => $"{FormatFileSize((long)UploadSpeed)}/s";
        public string SeedsDisplay => $"{ConnectedSeeds}/{Seeds}";
        public string PeersDisplay => $"{ConnectedPeers}/{Peers}";
        
        public string EtaFormatted
        {
            get
            {
                if (Eta == TimeSpan.MaxValue || Eta.TotalSeconds <= 0)
                    return "?";
                if (Eta.TotalDays >= 1)
                    return $"{(int)Eta.TotalDays}d {Eta.Hours}h";
                if (Eta.TotalHours >= 1)
                    return $"{(int)Eta.TotalHours}h {Eta.Minutes}m";
                if (Eta.TotalMinutes >= 1)
                    return $"{(int)Eta.TotalMinutes}m {Eta.Seconds}s";
                return $"{Eta.Seconds}s";
            }
        }

        public string StatusText => Status switch
        {
            TorrentDownloadStatus.Stopped => "Stopped",
            TorrentDownloadStatus.Checking => "Checking...",
            TorrentDownloadStatus.Downloading => $"Downloading ({Progress:F1}%)",
            TorrentDownloadStatus.Seeding => "Seeding",
            TorrentDownloadStatus.Paused => "Paused",
            TorrentDownloadStatus.Queued => "Queued",
            TorrentDownloadStatus.Error => "Error",
            TorrentDownloadStatus.Metadata => "Getting metadata...",
            TorrentDownloadStatus.Completed => "Completed",
            _ => "Unknown"
        };

        public bool IsActive => Status == TorrentDownloadStatus.Downloading || 
                               Status == TorrentDownloadStatus.Seeding ||
                               Status == TorrentDownloadStatus.Checking ||
                               Status == TorrentDownloadStatus.Metadata;

        public bool CanStart => Status == TorrentDownloadStatus.Stopped || 
                               Status == TorrentDownloadStatus.Paused ||
                               Status == TorrentDownloadStatus.Error;

        public bool CanPause => Status == TorrentDownloadStatus.Downloading || 
                               Status == TorrentDownloadStatus.Seeding;

        public bool CanStop => Status != TorrentDownloadStatus.Stopped;

        /// <summary>
        /// Creates a TorrentDownloadItem from TorrentInfo.
        /// </summary>
        public static TorrentDownloadItem FromTorrentInfo(TorrentInfo info, string savePath)
        {
            return new TorrentDownloadItem
            {
                InfoHash = info.InfoHash,
                Name = info.Name,
                TotalBytes = info.SelectedSize > 0 ? info.SelectedSize : info.TotalSize,
                SavePath = savePath,
                TorrentInfo = info,
                Files = info.Files.ToList(),
                Trackers = info.Trackers.ToList()
            };
        }

        private void UpdateProgress()
        {
            if (TotalBytes > 0)
            {
                Progress = (double)DownloadedBytes / TotalBytes * 100;
            }
        }

        private void UpdateRatio()
        {
            if (DownloadedBytes > 0)
            {
                Ratio = (double)UploadedBytes / DownloadedBytes;
            }
        }

        private void UpdateEta()
        {
            if (DownloadSpeed > 0 && TotalBytes > DownloadedBytes)
            {
                var remainingBytes = TotalBytes - DownloadedBytes;
                var seconds = remainingBytes / DownloadSpeed;
                Eta = TimeSpan.FromSeconds(seconds);
            }
            else
            {
                Eta = TimeSpan.MaxValue;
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
    /// Torrent download status.
    /// </summary>
    public enum TorrentDownloadStatus
    {
        Stopped,
        Queued,
        Checking,
        Metadata,
        Downloading,
        Seeding,
        Paused,
        Completed,
        Error
    }
}
