using System;
using System.Linq;
using SwiftGrab.Models;

namespace SwiftGrab.ViewModels
{
    /// <summary>
    /// UI wrapper around <see cref="DownloadItem"/> that provides change notification
    /// and computed presentation properties. The underlying model remains a plain data object.
    /// </summary>
    public class DownloadItemViewModel : BaseViewModel
    {
        private readonly DownloadItem _model;
        private DateTime _lastUiProgressUpdateUtc;
        private long _lastDownloadedBytes;
        private long _lastTotalBytes;
        private DownloadStatus _lastStatus;
        private string _lastFileName;
        private string _lastStatusDetail;
        private string _lastErrorMessage;

        /// <summary>
        /// The underlying plain data model.
        /// </summary>
        public DownloadItem Model => _model;

        public DownloadItemViewModel(DownloadItem model)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));

            _lastDownloadedBytes = _model.DownloadedBytes;
            _lastTotalBytes = _model.TotalBytes;
            _lastStatus = _model.Status;
            _lastFileName = _model.FileName;
            _lastStatusDetail = _model.StatusDetail;
            _lastErrorMessage = _model.ErrorMessage;
            _lastUiProgressUpdateUtc = DateTime.MinValue;
        }

        /// <summary>
        /// Polls the underlying model for changes made externally (e.g. by DownloadManager on a background thread)
        /// and raises PropertyChanged for any stale properties. Call periodically from a UI timer.
        /// </summary>
        public void RefreshFromModel()
        {
            bool changed = false;

            if (_model.DownloadedBytes != _lastDownloadedBytes)
            {
                _lastDownloadedBytes = _model.DownloadedBytes;
                OnPropertyChanged(nameof(DownloadedBytes));
                changed = true;
            }

            if (_model.TotalBytes != _lastTotalBytes)
            {
                _lastTotalBytes = _model.TotalBytes;
                OnPropertyChanged(nameof(TotalBytes));
                changed = true;
            }

            if (_model.Status != _lastStatus)
            {
                _lastStatus = _model.Status;
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(StatusDetail));
                changed = true;
            }

            if (!string.Equals(_model.FileName, _lastFileName, StringComparison.Ordinal))
            {
                _lastFileName = _model.FileName;
                OnPropertyChanged(nameof(FileName));
            }

            if (!string.Equals(_model.StatusDetail, _lastStatusDetail, StringComparison.Ordinal))
            {
                _lastStatusDetail = _model.StatusDetail;
                OnPropertyChanged(nameof(StatusDetail));
            }

            if (!string.Equals(_model.ErrorMessage, _lastErrorMessage, StringComparison.Ordinal))
            {
                _lastErrorMessage = _model.ErrorMessage;
                OnPropertyChanged(nameof(ErrorMessage));
            }

            if (changed)
            {
                OnPropertyChanged(nameof(Progress));
                OnPropertyChanged(nameof(SpeedDisplay));
                OnPropertyChanged(nameof(InstantSpeedDisplay));
                OnPropertyChanged(nameof(TimeLeftDisplay));
                OnPropertyChanged(nameof(TotalSpeedBytesPerSec));
                OnPropertyChanged(nameof(InstantSpeedBytesPerSec));
                OnPropertyChanged(nameof(ActiveSegmentCount));
                OnPropertyChanged(nameof(StalledSegmentCount));
                OnPropertyChanged(nameof(ChunkSizeDisplay));
            }
        }

        // ── Identity / path properties (delegates to model) ──

        public string Id => _model.Id;

        public string Url
        {
            get => _model.Url;
            set { _model.Url = value; OnPropertyChanged(); }
        }

        public string FileName
        {
            get => _model.FileName;
            set { _model.FileName = value; OnPropertyChanged(); }
        }

        public string FilePath
        {
            get => _model.FilePath;
            set { _model.FilePath = value; OnPropertyChanged(); }
        }

        public bool OverwriteExisting
        {
            get => _model.OverwriteExisting;
            set { _model.OverwriteExisting = value; OnPropertyChanged(); }
        }

        public bool SupportsResume
        {
            get => _model.SupportsResume;
            set { _model.SupportsResume = value; OnPropertyChanged(); }
        }

        public int SegmentCount
        {
            get => _model.SegmentCount;
            set { _model.SegmentCount = value; OnPropertyChanged(); }
        }

        public int SpeedLimitKBps
        {
            get => _model.SpeedLimitKBps;
            set { _model.SpeedLimitKBps = value; OnPropertyChanged(); }
        }

        public string ErrorMessage
        {
            get => _model.ErrorMessage;
            set { _model.ErrorMessage = value; OnPropertyChanged(); }
        }

        public string Category
        {
            get => _model.Category;
            set { _model.Category = value; OnPropertyChanged(); }
        }

        public string Description
        {
            get => _model.Description;
            set { _model.Description = value; OnPropertyChanged(); }
        }

        public DateTime DateAdded
        {
            get => _model.DateAdded;
            set { _model.DateAdded = value; OnPropertyChanged(); }
        }

        // ── Progress / transfer properties (with cascading notifications) ──

        public long DownloadedBytes
        {
            get => _model.DownloadedBytes;
            set
            {
                _model.DownloadedBytes = value;
                RaiseProgressRelatedChanges();
            }
        }

        public long TotalBytes
        {
            get => _model.TotalBytes;
            set
            {
                _model.TotalBytes = value;
                RaiseProgressRelatedChanges();
            }
        }

        public DownloadStatus Status
        {
            get => _model.Status;
            set
            {
                _model.Status = value;
                RaiseProgressRelatedChanges(force: true);
                OnPropertyChanged(nameof(StatusDetail));
            }
        }

        private void RaiseProgressRelatedChanges(bool force = false)
        {
            var now = DateTime.UtcNow;
            var shouldRaise = force
                || (now - _lastUiProgressUpdateUtc) >= TimeSpan.FromMilliseconds(100)
                || _model.Status != _lastStatus;

            if (!shouldRaise)
            {
                return;
            }

            _lastUiProgressUpdateUtc = now;
            _lastStatus = _model.Status;

            if (_model.DownloadedBytes != _lastDownloadedBytes)
            {
                _lastDownloadedBytes = _model.DownloadedBytes;
                OnPropertyChanged(nameof(DownloadedBytes));
            }

            if (_model.TotalBytes != _lastTotalBytes)
            {
                _lastTotalBytes = _model.TotalBytes;
                OnPropertyChanged(nameof(TotalBytes));
            }

            OnPropertyChanged(nameof(Progress));
            OnPropertyChanged(nameof(SpeedDisplay));
            OnPropertyChanged(nameof(TimeLeftDisplay));
        }

        /// <summary>
        /// Contextual status detail for UI display (e.g. "Connecting...", "Network error: ...").
        /// </summary>
        public string StatusDetail
        {
            get => _model.StatusDetail;
            set
            {
                _model.StatusDetail = value;
                OnPropertyChanged();
            }
        }

        // ── Computed UI-only properties ──

        /// <summary>
        /// Overall download progress (0–100).
        /// </summary>
        public double Progress => _model.Progress;

        /// <summary>
        /// Combined download speed across all active segments in bytes per second (lifetime average).
        /// </summary>
        public double TotalSpeedBytesPerSec =>
            _model.Segments?.Where(s => !s.IsCompleted).Sum(s => s.SpeedBytesPerSec) ?? 0;

        /// <summary>
        /// Real-time instantaneous speed from the rolling 3-second window across all segments.
        /// </summary>
        public double InstantSpeedBytesPerSec =>
            _model.Segments?.Where(s => !s.IsCompleted).Sum(s => s.InstantSpeedBytesPerSec) ?? 0;

        /// <summary>
        /// Number of actively downloading segments (not completed, not stalled).
        /// </summary>
        public int ActiveSegmentCount =>
            _model.Segments?.Count(s => !s.IsCompleted && !s.IsStalled) ?? 0;

        /// <summary>
        /// Number of stalled segments (no progress for > 10 seconds).
        /// </summary>
        public int StalledSegmentCount =>
            _model.Segments?.Count(s => s.IsStalled) ?? 0;

        /// <summary>
        /// Current adaptive buffer size being used by segments.
        /// </summary>
        public string ChunkSizeDisplay
        {
            get
            {
                var avgBuffer = _model.Segments?.Where(s => !s.IsCompleted)
                    .Select(s => s.CurrentBufferSize)
                    .DefaultIfEmpty(512 * 1024)
                    .Average() ?? 512 * 1024;

                if (avgBuffer >= 1024 * 1024) return $"{avgBuffer / (1024.0 * 1024.0):F1} MB";
                return $"{avgBuffer / 1024.0:F0} KB";
            }
        }

        /// <summary>
        /// Display-friendly instantaneous speed string (more responsive than SpeedDisplay).
        /// </summary>
        public string InstantSpeedDisplay
        {
            get
            {
                double speed = InstantSpeedBytesPerSec;
                if (speed <= 0 || Status != DownloadStatus.Downloading) return "-";
                if (speed >= 1_000_000) return $"{speed / 1_000_000:F1} MB/s";
                if (speed >= 1_000) return $"{speed / 1_000:F1} KB/s";
                return $"{speed:F0} B/s";
            }
        }

        /// <summary>
        /// Display-friendly speed string.
        /// </summary>
        public string SpeedDisplay
        {
            get
            {
                // Prefer instantaneous speed for more responsive display
                double speed = InstantSpeedBytesPerSec > 0 ? InstantSpeedBytesPerSec : TotalSpeedBytesPerSec;
                if (speed <= 0 || Status != DownloadStatus.Downloading) return "-";
                if (speed >= 1_000_000) return $"{speed / 1_000_000:F1} MB/s";
                if (speed >= 1_000) return $"{speed / 1_000:F1} KB/s";
                return $"{speed:F0} B/s";
            }
        }

        /// <summary>
        /// Display-friendly time remaining string using smoothed ETA.
        /// </summary>
        public string TimeLeftDisplay
        {
            get
            {
                if (Status == DownloadStatus.Completed) return "Done";
                if (Status != DownloadStatus.Downloading) return "-";

                // Use instantaneous speed for more responsive ETA
                double speed = InstantSpeedBytesPerSec > 0 ? InstantSpeedBytesPerSec : TotalSpeedBytesPerSec;
                if (speed <= 0) return "Calculating...";

                double remaining = TotalBytes - DownloadedBytes;
                double seconds = remaining / speed;

                if (seconds < 60) return $"{seconds:F0}s";
                if (seconds < 3600) return $"{(int)(seconds / 60)}m {(int)(seconds % 60)}s";
                return $"{seconds / 3600:F1}h";
            }
        }

        /// <summary>
        /// Creates a <see cref="DownloadItemViewModel"/> wrapping the given model.
        /// </summary>
        public static DownloadItemViewModel Wrap(DownloadItem model) => new(model);
    }
}
