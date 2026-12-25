using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MahApps.Metro.Controls;
using SwiftGrab.Models;
using SwiftGrab.Services;
using SwiftGrab.ViewModels;
using Microsoft.Extensions.DependencyInjection;

using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace SwiftGrab.Views
{
    /// <summary>
    /// Active Download Window - Shows real-time download progress with segment visualization.
    /// </summary>
    public partial class ActiveDownloadWindow : MetroWindow, INotifyPropertyChanged
    {
        private readonly DispatcherTimer _refreshTimer;
        private DownloadItemViewModel? _downloadItem;
        private bool _detailsVisible = true;
        private bool _speedLimitEnabled;
        private int _speedLimitKBps;
        private bool _playSoundOnComplete = true;
        private bool _showNotificationOnComplete = true;
        private bool _openFolderOnComplete;
        private bool _closeWindowOnComplete;
        private bool _runCommandOnComplete;
        private string _commandToRun = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        #region Properties

        public DownloadItemViewModel? DownloadItem
        {
            get => _downloadItem;
            set
            {
                if (_downloadItem != null)
                {
                    _downloadItem.PropertyChanged -= DownloadItem_PropertyChanged;
                }
                _downloadItem = value;
                if (_downloadItem != null)
                {
                    _downloadItem.PropertyChanged += DownloadItem_PropertyChanged;
                }
                OnPropertyChanged();
                RefreshAllProperties();
            }
        }

        public string WindowTitle => $"{ProgressPercent:F0}%_{DownloadItem?.FileName ?? "Download"}";

        public string Url => DownloadItem?.Url ?? string.Empty;

        public string StatusText
        {
            get
            {
                if (DownloadItem == null) return "Unknown";

                // Prefer the granular StatusDetail when available
                if (!string.IsNullOrEmpty(DownloadItem.StatusDetail))
                    return DownloadItem.StatusDetail;

                return DownloadItem.Status switch
                {
                    DownloadStatus.Pending => "Waiting to start...",
                    DownloadStatus.Downloading => "Receiving data...",
                    DownloadStatus.Paused => "Paused by user",
                    DownloadStatus.Completed => "Download complete",
                    DownloadStatus.Failed => $"Error: {DownloadItem.ErrorMessage}",
                    DownloadStatus.Canceled => "Canceled by user",
                    _ => "Unknown"
                };
            }
        }

        public string FileSizeDisplay => FormatBytes(DownloadItem?.TotalBytes ?? 0);

        public string DownloadedDisplay => FormatBytes(DownloadItem?.DownloadedBytes ?? 0);

        public double ProgressPercent => DownloadItem?.Progress ?? 0;

        public string TransferRateDisplay => DownloadItem?.InstantSpeedDisplay ?? "0 KB/s";

        /// <summary>
        /// Average speed display (lifetime average) for comparison with instantaneous.
        /// </summary>
        public string AvgSpeedDisplay
        {
            get
            {
                double speed = DownloadItem?.TotalSpeedBytesPerSec ?? 0;
                if (speed <= 0) return "-";
                if (speed >= 1_000_000) return $"{speed / 1_000_000:F1} MB/s";
                if (speed >= 1_000) return $"{speed / 1_000:F1} KB/s";
                return $"{speed:F0} B/s";
            }
        }

        /// <summary>
        /// Current download speed in bytes per second for the SpeedGraph control.
        /// Uses instantaneous speed for responsive graphing.
        /// </summary>
        public double CurrentSpeedBytesPerSecond => DownloadItem?.InstantSpeedBytesPerSec ?? 0;

        public string TimeLeftDisplay => DownloadItem?.TimeLeftDisplay ?? "Calculating...";

        public bool SupportsResume => DownloadItem?.SupportsResume ?? false;

        /// <summary>
        /// Display-friendly active segments info with stall warning.
        /// </summary>
        public string ActiveSegmentsDisplay
        {
            get
            {
                int active = DownloadItem?.ActiveSegmentCount ?? 0;
                int stalled = DownloadItem?.StalledSegmentCount ?? 0;
                int total = DownloadItem?.SegmentCount ?? 0;

                if (stalled > 0)
                    return $"{active}/{total} active ({stalled} stalled)";
                return $"{active}/{total} active";
            }
        }

        /// <summary>
        /// Current adaptive chunk/buffer size display.
        /// </summary>
        public string ChunkSizeDisplay => DownloadItem?.ChunkSizeDisplay ?? "512 KB";

        public string PauseResumeText => DownloadItem?.Status == DownloadStatus.Paused ? "Resume" : "Pause";

        public bool SpeedLimitEnabled
        {
            get => _speedLimitEnabled;
            set { _speedLimitEnabled = value; OnPropertyChanged(); ApplySpeedLimit(); }
        }

        public int SpeedLimitKBps
        {
            get => _speedLimitKBps;
            set { _speedLimitKBps = value; OnPropertyChanged(); ApplySpeedLimit(); }
        }

        public bool PlaySoundOnComplete
        {
            get => _playSoundOnComplete;
            set { _playSoundOnComplete = value; OnPropertyChanged(); }
        }

        public bool ShowNotificationOnComplete
        {
            get => _showNotificationOnComplete;
            set { _showNotificationOnComplete = value; OnPropertyChanged(); }
        }

        public bool OpenFolderOnComplete
        {
            get => _openFolderOnComplete;
            set { _openFolderOnComplete = value; OnPropertyChanged(); }
        }

        public bool CloseWindowOnComplete
        {
            get => _closeWindowOnComplete;
            set { _closeWindowOnComplete = value; OnPropertyChanged(); }
        }

        public bool RunCommandOnComplete
        {
            get => _runCommandOnComplete;
            set { _runCommandOnComplete = value; OnPropertyChanged(); }
        }

        public string CommandToRun
        {
            get => _commandToRun;
            set { _commandToRun = value; OnPropertyChanged(); }
        }

        public ObservableCollection<SegmentDisplayItem> Segments { get; } = new();

        public ObservableCollection<SegmentBlockItem> SegmentBlocks { get; } = new();

        #endregion

        public ActiveDownloadWindow()
        {
            InitializeComponent();
            DataContext = this;

            // Register with window manager for proper focus handling
            this.Loaded += (s, e) =>
            {
                WindowIntegrationHelper.RegisterWindow(this);
            };

            this.Closing += (s, e) =>
            {
                WindowIntegrationHelper.UnregisterWindow(this);
            };

            _refreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _refreshTimer.Tick += RefreshTimer_Tick;
        }

        public ActiveDownloadWindow(DownloadItemViewModel downloadItem) : this()
        {
            DownloadItem = downloadItem;
            InitializeSegments();
            _refreshTimer.Start();
        }

        private void InitializeSegments()
        {
            if (DownloadItem == null) return;

            Segments.Clear();
            SegmentBlocks.Clear();

            // Use real segment data when available, otherwise create placeholders
            var modelSegments = DownloadItem.Model.Segments;
            int segmentCount = modelSegments?.Count ?? (DownloadItem.SegmentCount > 0 ? DownloadItem.SegmentCount : 8);

            for (int i = 0; i < segmentCount; i++)
            {
                Segments.Add(new SegmentDisplayItem
                {
                    SegmentNumber = i + 1,
                    Downloaded = 0,
                    StatusInfo = "Pending..."
                });

                SegmentBlocks.Add(new SegmentBlockItem
                {
                    Index = i,
                    Progress = 0,
                    IsActive = false
                });
            }
        }

        private void RefreshTimer_Tick(object? sender, EventArgs e)
        {
            if (DownloadItem == null) return;

            // Sync ViewModel with model changes made by DownloadManager on background threads
            DownloadItem.RefreshFromModel();

            // Refresh all bound display properties
            RefreshAllProperties();
            UpdateSegmentVisualization();

            // Stop the timer once the download reaches a terminal state
            if (DownloadItem.Status is DownloadStatus.Completed or DownloadStatus.Failed or DownloadStatus.Canceled)
            {
                _refreshTimer.Stop();
                CheckCompletionActions();
            }
            // Pause the timer when download is paused to save CPU; it restarts on resume
            else if (DownloadItem.Status == DownloadStatus.Paused)
            {
                _refreshTimer.Stop();
            }
        }

        private void DownloadItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                switch (e.PropertyName)
                {
                    case nameof(DownloadItemViewModel.Progress):
                        OnPropertyChanged(nameof(ProgressPercent));
                        OnPropertyChanged(nameof(WindowTitle));
                        break;
                    case nameof(DownloadItemViewModel.Status):
                        OnPropertyChanged(nameof(StatusText));
                        OnPropertyChanged(nameof(PauseResumeText));
                        OnPropertyChanged(nameof(SupportsResume));
                        // Restart timer when download resumes from paused
                        if (DownloadItem?.Status == DownloadStatus.Downloading && !_refreshTimer.IsEnabled)
                        {
                            _refreshTimer.Start();
                        }
                        break;
                    case nameof(DownloadItemViewModel.StatusDetail):
                        OnPropertyChanged(nameof(StatusText));
                        break;
                    case nameof(DownloadItemViewModel.SpeedDisplay):
                        OnPropertyChanged(nameof(TransferRateDisplay));
                        OnPropertyChanged(nameof(AvgSpeedDisplay));
                        OnPropertyChanged(nameof(CurrentSpeedBytesPerSecond));
                        OnPropertyChanged(nameof(ActiveSegmentsDisplay));
                        OnPropertyChanged(nameof(ChunkSizeDisplay));
                        break;
                    case nameof(DownloadItemViewModel.TimeLeftDisplay):
                        OnPropertyChanged(nameof(TimeLeftDisplay));
                        break;
                    case nameof(DownloadItemViewModel.DownloadedBytes):
                        OnPropertyChanged(nameof(DownloadedDisplay));
                        break;
                    case nameof(DownloadItemViewModel.TotalBytes):
                        OnPropertyChanged(nameof(FileSizeDisplay));
                        break;
                }
            });
        }

        private void UpdateSegmentVisualization()
        {
            if (DownloadItem == null) return;

            var modelSegments = DownloadItem.Model.Segments;

            // Ensure display collections match real segment count when segments arrive
            if (modelSegments != null && modelSegments.Count != Segments.Count)
            {
                InitializeSegments();
            }

            if (modelSegments == null || modelSegments.Count == 0)
            {
                return;
            }

            for (int i = 0; i < modelSegments.Count && i < Segments.Count; i++)
            {
                var real = modelSegments[i];
                var display = Segments[i];
                var block = SegmentBlocks[i];

                long segmentTotal = real.End - real.Start + 1;
                double segmentPercent = segmentTotal > 0 ? (double)real.Downloaded / segmentTotal * 100.0 : 0;

                display.Downloaded = real.Downloaded;
                display.StatusInfo = real.IsCompleted
                    ? "Complete"
                    : real.Downloaded > 0
                        ? "Receiving data..."
                        : "Pending...";

                block.Progress = segmentPercent;
                block.IsActive = real.Downloaded > 0 && !real.IsCompleted;
            }
        }

        private void CheckCompletionActions()
        {
            if (DownloadItem?.Status != DownloadStatus.Completed) return;

            if (PlaySoundOnComplete)
            {
                System.Media.SystemSounds.Asterisk.Play();
            }

            if (ShowNotificationOnComplete)
            {
                NotificationService.Instance.ShowCompletion(
                    "Download Complete",
                    $"{DownloadItem.FileName} has finished downloading.",
                    DownloadItem.FilePath);
            }

            if (OpenFolderOnComplete && !string.IsNullOrEmpty(DownloadItem.FilePath))
            {
                try
                {
                    var directory = System.IO.Path.GetDirectoryName(DownloadItem.FilePath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{DownloadItem.FilePath}\"");
                    }
                }
                catch { }
            }

            if (RunCommandOnComplete && !string.IsNullOrEmpty(CommandToRun))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = CommandToRun,
                        UseShellExecute = true
                    });
                }
                catch { }
            }

            if (CloseWindowOnComplete)
            {
                Close();
            }
        }

        private void ApplySpeedLimit()
        {
            // Speed limit would be applied through the DownloadService
            // This is a placeholder for the actual implementation
            if (DownloadItem != null)
            {
                DownloadItem.SpeedLimitKBps = SpeedLimitEnabled ? SpeedLimitKBps : 0;
            }
        }

        private void RefreshAllProperties()
        {
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(Url));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(FileSizeDisplay));
            OnPropertyChanged(nameof(DownloadedDisplay));
            OnPropertyChanged(nameof(ProgressPercent));
            OnPropertyChanged(nameof(TransferRateDisplay));
            OnPropertyChanged(nameof(AvgSpeedDisplay));
            OnPropertyChanged(nameof(CurrentSpeedBytesPerSecond));
            OnPropertyChanged(nameof(TimeLeftDisplay));
            OnPropertyChanged(nameof(SupportsResume));
            OnPropertyChanged(nameof(PauseResumeText));
            OnPropertyChanged(nameof(ActiveSegmentsDisplay));
            OnPropertyChanged(nameof(ChunkSizeDisplay));
        }

        #region Event Handlers

        private void ToggleDetails_Click(object sender, RoutedEventArgs e)
        {
            _detailsVisible = !_detailsVisible;

            if (_detailsVisible)
            {
                SegmentsDataGrid.Visibility = Visibility.Visible;
                ToggleDetailsBtn.Content = "Hide details";
                Height = 520;
            }
            else
            {
                SegmentsDataGrid.Visibility = Visibility.Collapsed;
                ToggleDetailsBtn.Content = "Show details";
                Height = 320;
            }
        }

        private void PauseResume_Click(object sender, RoutedEventArgs e)
        {
            if (DownloadItem == null) return;

            var manager = App.Services.GetRequiredService<DownloadManager>();
            if (DownloadItem.Status is DownloadStatus.Paused or DownloadStatus.Failed or DownloadStatus.Canceled)
                _ = manager.StartDownloadAsync(DownloadItem.Model);
            else if (DownloadItem.Status == DownloadStatus.Downloading)
                manager.PauseDownload(DownloadItem.Model);
            DownloadItem.RefreshFromModel();

            OnPropertyChanged(nameof(PauseResumeText));
            OnPropertyChanged(nameof(StatusText));
        }

        private void CancelDownload_Click(object sender, RoutedEventArgs e)
        {
            var result = System.Windows.MessageBox.Show(
                "Are you sure you want to cancel this download?",
                "Cancel Download",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                if (DownloadItem != null)
                {
                    _ = App.Services.GetRequiredService<DownloadManager>().CancelDownloadAsync(DownloadItem.Model);
                }
                Close();
            }
        }

        private void BrowseCommand_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Command or Script",
                Filter = "Executable files (*.exe;*.bat;*.cmd)|*.exe;*.bat;*.cmd|All files (*.*)|*.*"
            };

            if (dialog.ShowDialog() == true)
            {
                CommandToRun = dialog.FileName;
            }
        }

        #endregion

        private static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            int order = 0;
            double size = bytes;

            while (size >= 1024 && order < sizes.Length - 1)
            {
                order++;
                size /= 1024;
            }

            return $"{size:0.###} {sizes[order]}";
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            _refreshTimer.Stop();
            if (DownloadItem != null)
            {
                DownloadItem.PropertyChanged -= DownloadItem_PropertyChanged;
            }
            base.OnClosing(e);
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    /// <summary>
    /// Display model for individual download segments in the DataGrid.
    /// </summary>
    public class SegmentDisplayItem : INotifyPropertyChanged
    {
        private int _segmentNumber;
        private long _downloaded;
        private string _statusInfo = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int SegmentNumber
        {
            get => _segmentNumber;
            set { _segmentNumber = value; OnPropertyChanged(); }
        }

        public long Downloaded
        {
            get => _downloaded;
            set { _downloaded = value; OnPropertyChanged(); OnPropertyChanged(nameof(DownloadedDisplay)); }
        }

        public string DownloadedDisplay => FormatBytes(Downloaded);

        public string StatusInfo
        {
            get => _statusInfo;
            set { _statusInfo = value; OnPropertyChanged(); }
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] sizes = { "B", "KB", "MB", "GB" };
            int order = 0;
            double size = bytes;
            while (size >= 1024 && order < sizes.Length - 1)
            {
                order++;
                size /= 1024;
            }
            return $"{size:0.###} {sizes[order]}";
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    /// <summary>
    /// Display model for segment visualization blocks.
    /// </summary>
    public class SegmentBlockItem : INotifyPropertyChanged
    {
        private int _index;
        private double _progress;
        private bool _isActive;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int Index
        {
            get => _index;
            set { _index = value; OnPropertyChanged(); }
        }

        public double Progress
        {
            get => _progress;
            set { _progress = value; OnPropertyChanged(); OnPropertyChanged(nameof(BlockColor)); OnPropertyChanged(nameof(Tooltip)); }
        }

        public bool IsActive
        {
            get => _isActive;
            set { _isActive = value; OnPropertyChanged(); OnPropertyChanged(nameof(BlockColor)); }
        }

        public Brush BlockColor
        {
            get
            {
                if (Progress >= 100)
                    return new SolidColorBrush(Color.FromRgb(0, 170, 136)); // Completed - darker teal
                if (IsActive || Progress > 0)
                    return new SolidColorBrush(Color.FromRgb(0, 212, 170)); // Active - bright teal
                return new SolidColorBrush(Color.FromRgb(61, 61, 92)); // Pending - gray
            }
        }

        public string Tooltip => $"Segment {Index + 1}: {Progress:F1}%";

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
