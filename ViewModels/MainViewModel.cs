using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows.Data;
using System.Windows.Input;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using SwiftGrab.Helpers;
using SwiftGrab.Models;
using SwiftGrab.Services;

namespace SwiftGrab.ViewModels
{
    public class MainViewModel : BaseViewModel
    {
        private readonly DownloadManager _downloadManager;
        private readonly DownloadHistoryService _historyService;
        private static string DefaultDownloadsFolder => SettingsService.CurrentSettings.DefaultDownloadFolder;
        private readonly System.Windows.Threading.DispatcherTimer _autoSaveTimer;

        public ObservableCollection<DownloadItemViewModel> Downloads { get; } = new();
        public ObservableCollection<DownloadSegment> Segments { get; } = new();

        /// <summary>
        /// Toast notifications collection for UI binding.
        /// </summary>
        public ObservableCollection<ToastNotification> Notifications => NotificationService.Instance.Notifications;

        /// <summary>
        /// Filtered, sortable view over <see cref="Downloads"/>.
        /// Bind the DataGrid to this property instead of the raw collection.
        /// </summary>
        public ICollectionView DownloadsView { get; }

        private DownloadItemViewModel? _selectedItem;
        public DownloadItemViewModel? SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (SetProperty(ref _selectedItem, value))
                {
                    UpdateSegmentsDisplay();
                }
            }
        }

        private string _title = "SwiftGrab � Download Manager";
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }

        private string _status = "Ready";
        public string Status
        {
            get => _status;
            set => SetProperty(ref _status, value);
        }

        private double _progress;
        public double Progress
        {
            get => _progress;
            set => SetProperty(ref _progress, value);
        }

        // Commands
        public ICommand AddDownloadCommand { get; }
        public ICommand StartDownloadCommand { get; }
        public ICommand PauseSelectedCommand { get; }
        public ICommand PauseAllCommand { get; }
        public ICommand DeleteSelectedCommand { get; }
        public ICommand ClearCompletedCommand { get; }
        public ICommand StartQueueCommand { get; }
        public ICommand StopQueueCommand { get; }
        public ICommand ShowCompletedCommand { get; }
        public ICommand ShowInProgressCommand { get; }
        public ICommand ShowAllCommand { get; }

        public MainViewModel(DownloadManager downloadManager)
        {
            _downloadManager = downloadManager ?? throw new ArgumentNullException(nameof(downloadManager));
            _historyService = DownloadHistoryService.Instance;

            _downloadManager.StatusChanged += (_, message) => Status = message;
            _downloadManager.ProgressChanged += (_, value) => Progress = value;

            // Initialize commands
            AddDownloadCommand = new RelayCommand(_ => { /* Handled in View */ });
            StartDownloadCommand = new RelayCommand(_ => StartSelectedDownload(),
                _ => SelectedItem?.Status is DownloadStatus.Pending or DownloadStatus.Paused or DownloadStatus.Failed or DownloadStatus.Canceled);
            PauseSelectedCommand = new RelayCommand(_ => PauseSelected(), _ => SelectedItem != null);
            PauseAllCommand = new RelayCommand(_ => PauseAllDownloads());
            DeleteSelectedCommand = new RelayCommand(_ => DeleteSelected(), _ => SelectedItem != null);
            ClearCompletedCommand = new RelayCommand(_ => ClearCompletedDownloads());
            StartQueueCommand = new RelayCommand(_ => StartQueueDownloads());
            StopQueueCommand = new RelayCommand(_ => StopQueueDownloads());
            ShowCompletedCommand = new RelayCommand(_ => FilterByCategory("Completed"));
            ShowInProgressCommand = new RelayCommand(_ => FilterByCategory("InProgress"));
            ShowAllCommand = new RelayCommand(_ => FilterByCategory("All"));

            DownloadsView = CollectionViewSource.GetDefaultView(Downloads);
            DownloadsView.Filter = FilterDownloadItem;

            // Load saved download history
            LoadDownloadHistory();

            // Auto-save every 30 seconds
            _autoSaveTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(30)
            };
            _autoSaveTimer.Tick += (_, _) => SaveDownloadHistory();
            _autoSaveTimer.Start();
        }

        public Task CancelAsync(DownloadItemViewModel item) => _downloadManager.CancelDownloadAsync(item.Model);

        public async Task ShutdownAsync()
        {
            _autoSaveTimer.Stop();
            await _downloadManager.ShutdownAsync();
            SaveDownloadHistory();
        }

        /// <summary>
        /// Loads saved download history from disk. Called on startup.
        /// </summary>
        private void LoadDownloadHistory()
        {
            try
            {
                var savedItems = _historyService.LoadAsDownloadItems();
                foreach (var item in savedItems)
                {
                    var vm = DownloadItemViewModel.Wrap(item);
                    Downloads.Add(vm);
                }

                if (savedItems.Count > 0)
                {
                    Status = $"Restored {savedItems.Count} download(s) from history";

                    // Auto-resume if enabled
                    if (SettingsService.Instance?.Settings.ResumeUnfinishedOnStartup == true)
                    {
                        var paused = Downloads.Where(d => d.Status == DownloadStatus.Paused && d.Model.SupportsResume)
                            .Select(d => d.Model).ToList();
                        if (paused.Count > 0) _downloadManager.StartQueue(paused);
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load history: {ex.Message}");
            }
        }

        /// <summary>
        /// Saves current downloads to disk. Called periodically and on shutdown.
        /// </summary>
        public void SaveDownloadHistory()
        {
            try
            {
                var models = Downloads.Select(vm => vm.Model).ToList();
                _historyService.Save(models);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save history: {ex.Message}");
            }
        }

        /// <summary>
        /// Adds a download with default category and immediate start.
        /// </summary>
        public void AddDownloadFromUrl(string url, string savePath, string? username = null, string? password = null)
        {
            AddDownloadFromUrl(url, savePath, "General", string.Empty, true, username, password);
        }

        /// <summary>
        /// Adds a download with full configuration from the Download File Info dialog.
        /// </summary>
        public void AddDownloadFromUrl(string url, string savePath, string category, string description, bool startImmediately, string? username = null, string? password = null)
        {
            if (string.IsNullOrWhiteSpace(url)) return;

            try
            {
                var model = _downloadManager.AddDownload(url, savePath, category, description, startImmediately, username, password);
                var vm = DownloadItemViewModel.Wrap(model);
                Downloads.Insert(0, vm);
                SelectedItem = vm;

                if (startImmediately)
                {
                    UpdateSegmentsDisplay();
                }
            }
            catch (UriFormatException ex)
            {
                Status = $"Invalid URL: {ex.Message}";
            }
            catch (ArgumentException ex)
            {
                Status = $"Invalid input: {ex.Message}";
            }
        }

        /// <summary>
        /// Adds a torrent file to the download queue.
        /// </summary>
        public void AddTorrentFile(string torrentPath, string? directory = null)
        {
            if (Downloads.Any(d => d.Model.Url == torrentPath && _downloadManager.IsDownloadActive(d.Model)))
            {
                Status = "This torrent is already downloading.";
                return;
            }
            var model = _downloadManager.AddTorrent(torrentPath, directory ?? DefaultDownloadsFolder);
            var vm = DownloadItemViewModel.Wrap(model);
            Downloads.Insert(0, vm);
            SelectedItem = vm;
        }

        /// <summary>
        /// Adds a video download with format selection from VideoInfo.
        /// </summary>
        public void AddVideoDownload(VideoInfo videoInfo, VideoFormat selectedFormat, string savePath, string? audioFormatId = null)
        {
            var model = _downloadManager.AddVideoDownload(videoInfo, selectedFormat, savePath, audioFormatId);
            var vm = DownloadItemViewModel.Wrap(model);
            Downloads.Insert(0, vm);
            SelectedItem = vm;
        }

        /// <summary>
        /// Adds a video download from URL with automatic best quality selection.
        /// Used for batch downloads.
        /// </summary>
        public void AddVideoDownloadFromUrl(string videoUrl, string savePath)
        {
            var model = _downloadManager.AddVideoDownloadFromUrl(videoUrl, savePath);
            var vm = DownloadItemViewModel.Wrap(model);
            Downloads.Insert(0, vm);
        }

        /// <summary>
        /// Adds an externally created <see cref="DownloadItem"/> (e.g. from browser integration).
        /// </summary>
        public DownloadItemViewModel AddExternalDownload(DownloadItem model)
        {
            ArgumentNullException.ThrowIfNull(model);
            var vm = DownloadItemViewModel.Wrap(model);
            Downloads.Add(vm);
            return vm;
        }

        internal bool AcceptBrowserJob(BrowserJob job)
        {
            // The browser may ask twice, for example after a slow start. The first request already does the work.
            if (Downloads.FirstOrDefault(d => d.Model.Url == job.Url && _downloadManager.IsDownloadActive(d.Model)) is { } active)
            {
                SelectedItem = active;
                return true;
            }
            var folder = DefaultDownloadsFolder;
            System.IO.Directory.CreateDirectory(folder);
            var count = Downloads.Count;
            if (job.Kind == DownloadKind.Torrent) AddTorrentFile(job.Url, folder);
            else if (job.Kind == DownloadKind.Video)
            {
                var item = _downloadManager.AddVideoDownloadFromUrl(job.Url, folder, job.Quality,
                    job.MediaUrl, job.Referrer, job.Title);
                Downloads.Insert(0, DownloadItemViewModel.Wrap(item));
            }
            else
            {
                var item = _downloadManager.AddDownload(job.Url, folder, "General", job.Title ?? string.Empty, true,
                    referrer: job.Referrer, userAgent: job.UserAgent);
                Downloads.Insert(0, DownloadItemViewModel.Wrap(item));
            }
            if (Downloads.Count == count) return false;
            SelectedItem = Downloads[0];
            return true;
        }

        private void StartSelectedDownload()
        {
            if (SelectedItem == null) return;
            _ = _downloadManager.StartDownloadAsync(SelectedItem.Model);
            UpdateSegmentsDisplay();
        }

        private void PauseSelected()
        {
            if (SelectedItem == null) return;

            _downloadManager.PauseDownload(SelectedItem.Model);
            SelectedItem.Status = SelectedItem.Model.Status;
        }

        private void PauseAllDownloads()
        {
            var models = Downloads.Select(vm => vm.Model).ToList();
            _downloadManager.PauseAll(models);
            foreach (var vm in Downloads.Where(d => d.Model.Status == DownloadStatus.Paused))
            {
                vm.Status = DownloadStatus.Paused;
            }
        }

        private void StartQueueDownloads()
        {
            var models = Downloads.Select(vm => vm.Model).ToList();
            _downloadManager.StartQueue(models);
            foreach (var vm in Downloads.Where(d => d.Model.Status == DownloadStatus.Downloading))
            {
                vm.Status = DownloadStatus.Downloading;
            }
        }

        private void StopQueueDownloads()
        {
            var models = Downloads.Select(vm => vm.Model).ToList();
            _downloadManager.StopQueue(models);
            foreach (var vm in Downloads.Where(d => d.Model.Status == DownloadStatus.Paused))
            {
                vm.Status = DownloadStatus.Paused;
            }
        }

        private void ClearCompletedDownloads()
        {
            var completed = Downloads.Where(d => d.Status == DownloadStatus.Completed).ToList();
            foreach (var vm in completed)
            {
                Downloads.Remove(vm);
            }
            Status = $"Cleared {completed.Count} completed downloads";
        }

        private void DeleteSelected()
        {
            if (SelectedItem == null) return;

            var vm = SelectedItem;
            _ = CancelAsync(vm);
            int index = Downloads.IndexOf(vm);
            Downloads.Remove(vm);

            if (Downloads.Count > 0)
            {
                SelectedItem = Downloads[Math.Min(index, Downloads.Count - 1)];
            }

            Status = $"Deleted: {vm.FileName}";
        }

        private void UpdateSegmentsDisplay()
        {
            Segments.Clear();
            if (SelectedItem is not null)
            {
                foreach (var segment in _downloadManager.GetSegments(SelectedItem.Model.Id))
                {
                    Segments.Add(segment);
                }
            }
        }

        #region Filtering

        private string _activeCategory = "All";
        private string _searchText = string.Empty;

        private bool FilterDownloadItem(object obj)
        {
            if (obj is not DownloadItemViewModel vm)
                return false;

            // Search text filter
            if (!string.IsNullOrWhiteSpace(_searchText) &&
                !vm.FileName.Contains(_searchText, StringComparison.OrdinalIgnoreCase) &&
                !vm.Url.Contains(_searchText, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return _activeCategory switch
            {
                "All" => true,
                "Compressed" => FileTypeHelper.IsCompressedFile(vm.FileName),
                "Documents" => FileTypeHelper.IsDocumentFile(vm.FileName),
                "Music" => FileTypeHelper.IsMusicFile(vm.FileName),
                "Programs" => FileTypeHelper.IsProgramFile(vm.FileName),
                "Video" => FileTypeHelper.IsVideoFile(vm.FileName),
                "InProgress" => vm.Status is DownloadStatus.Downloading or DownloadStatus.Pending,
                "Completed" => vm.Status == DownloadStatus.Completed,
                "Torrents" => vm.Model.Kind == DownloadKind.Torrent,
                _ => true
            };
        }

        /// <summary>
        /// Filters downloads by category (file type or status).
        /// Sets the active predicate on <see cref="DownloadsView"/> and refreshes.
        /// </summary>
        public void FilterByCategory(string category)
        {
            _activeCategory = category;
            DownloadsView.Refresh();

            int count = DownloadsView.Cast<object>().Count();
            Status = category == "All"
                ? $"Showing all downloads ({count})"
                : $"Showing {category} ({count})";
        }

        /// <summary>
        /// Filters downloads by search text (matches file name or URL).
        /// </summary>
        public void FilterBySearchText(string searchText)
        {
            _searchText = searchText ?? string.Empty;
            DownloadsView.Refresh();
        }

        #endregion
    }
}
