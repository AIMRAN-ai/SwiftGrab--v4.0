using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>Owns the lifetime of every transfer, including retries and queued starts.</summary>
    public sealed class DownloadManager
    {
        private sealed class Transfer(DownloadItem item)
        {
            public DownloadItem Item { get; } = item;
            public CancellationTokenSource Stop { get; } = new();
            public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public DownloadStatus? RequestedStatus { get; set; }
        }

        private readonly Func<YtDlpService> _createVideoService;
        private readonly Lazy<TorrentDownloadService> _torrents;
        private readonly object _gate = new();
        private readonly Dictionary<string, Transfer> _active = new();
        private readonly Queue<DownloadItem> _queue = new();
        private readonly ConcurrentDictionary<string, DownloadCoordinator> _activeCoordinators = new();
        private static AppSettings Settings => SettingsService.CurrentSettings;

        public DownloadManager(Func<YtDlpService> createVideoService, Lazy<TorrentDownloadService> torrents)
        {
            _createVideoService = createVideoService;
            _torrents = torrents;
        }

        public event EventHandler<string>? StatusChanged;
        public event EventHandler<double>? ProgressChanged;

        /// <summary>
        /// Returns the segments for the specified download, or empty if not found.
        /// </summary>
        public IReadOnlyList<DownloadSegment> GetSegments(string downloadId)
        {
            return _activeCoordinators.TryGetValue(downloadId, out var coordinator)
                ? coordinator.Segments
                : Array.Empty<DownloadSegment>();
        }

        public int ActiveDownloadCount { get { lock (_gate) return _active.Count; } }

        public bool IsDownloadActive(DownloadItem item)
        {
            lock (_gate) return _active.ContainsKey(item.Id);
        }

        internal static bool IsTorrentSource(string source) =>
            source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ||
            (Uri.TryCreate(source, UriKind.Absolute, out var uri) ? uri.AbsolutePath : source)
                .EndsWith(".torrent", StringComparison.OrdinalIgnoreCase);

        public DownloadItem AddDownload(
            string url,
            string savePath,
            string category,
            string description,
            bool startImmediately,
            string? username = null,
            string? password = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(url);
            ArgumentException.ThrowIfNullOrWhiteSpace(savePath);
            if (IsTorrentSource(url))
                return AddTorrent(url, savePath, startImmediately);

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new UriFormatException("Only HTTP and HTTPS are supported.");

            if (Directory.Exists(savePath) || Path.EndsInDirectorySeparator(savePath))
                savePath = Path.Combine(savePath, GetFileNameFromUrl(url));

            var item = new DownloadItem
            {
                FileName = Path.GetFileName(savePath),
                FilePath = Path.GetFullPath(savePath),
                Url = url,
                Category = category,
                Description = description,
                Credentials = string.IsNullOrEmpty(username) ? null : new System.Net.NetworkCredential(username, password)
            };
            if (startImmediately) _ = StartDownloadAsync(item);
            return item;
        }

        public DownloadItem AddTorrent(string source, string directory, bool startImmediately = true)
        {
            var item = new DownloadItem
            {
                Kind = DownloadKind.Torrent,
                Category = "Torrents",
                FileName = source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)
                    ? "Getting metadata..." : Path.GetFileNameWithoutExtension(source.Split('?')[0]),
                Url = source,
                TorrentDirectory = Path.GetFullPath(directory),
                FilePath = Path.GetFullPath(directory),
                SupportsResume = true
            };
            if (startImmediately) _ = StartDownloadAsync(item);
            return item;
        }

        public DownloadItem AddVideoDownload(VideoInfo videoInfo, VideoFormat selectedFormat, string savePath,
            string? audioFormatId = null)
        {
            var item = new DownloadItem
            {
                Kind = DownloadKind.Video,
                Category = "Video",
                FileName = Path.GetFileName(savePath),
                FilePath = Path.GetFullPath(savePath),
                Url = videoInfo.PageUrl,
                Description = $"{videoInfo.Title} - {selectedFormat.QualityLabel}",
                FormatSelector = audioFormatId == null ? selectedFormat.FormatId : $"{selectedFormat.FormatId}+{audioFormatId}",
                AudioOnly = selectedFormat.IsAudioOnly,
                TotalBytes = selectedFormat.FileSize ?? 0
            };
            _ = StartDownloadAsync(item);
            return item;
        }

        public DownloadItem AddVideoDownloadFromUrl(string videoUrl, string savePath, string? quality = null)
        {
            var item = new DownloadItem
            {
                Kind = DownloadKind.Video, Category = "Video", Url = videoUrl,
                FileName = "Extracting video info...", FilePath = Path.GetFullPath(savePath),
                AudioOnly = quality == "audio",
                FormatSelector = quality?.TrimEnd('p') switch
                {
                    "360" or "480" or "720" or "1080" or "1440" or "2160" or "4320" =>
                        $"bestvideo[height<={quality.TrimEnd('p')}]+bestaudio/best[height<={quality.TrimEnd('p')}]/best",
                    _ => null
                },
                NeedsVideoMetadata = true
            };
            _ = StartDownloadAsync(item);
            return item;
        }

        public Task StartDownloadAsync(DownloadItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            lock (_gate)
            {
                if (_active.TryGetValue(item.Id, out var current))
                    return current.RequestedStatus == DownloadStatus.Paused
                        ? RestartAfterPauseAsync(current) : current.Finished.Task;
                if (item.Status == DownloadStatus.Completed) return Task.CompletedTask;

                var transfer = new Transfer(item);
                _active.Add(item.Id, transfer);
                item.Status = DownloadStatus.Downloading;
                item.ErrorMessage = string.Empty;
                item.StatusDetail = "Connecting...";
                _ = Task.Run(() => RunAsync(transfer));
                return transfer.Finished.Task;
            }
        }

        private async Task RestartAfterPauseAsync(Transfer previous)
        {
            await previous.Finished.Task.ConfigureAwait(false);
            if (previous.Item.Status == DownloadStatus.Paused)
                await StartDownloadAsync(previous.Item).ConfigureAwait(false);
        }

        public Task CancelDownloadAsync(DownloadItem item) => StopAsync(item, DownloadStatus.Canceled);
        public void PauseDownload(DownloadItem item) => _ = StopAsync(item, DownloadStatus.Paused);

        private Task StopAsync(DownloadItem item, DownloadStatus status)
        {
            lock (_gate)
            {
                if (item.Status == DownloadStatus.Completed) return Task.CompletedTask;
                item.Status = status;
                item.StatusDetail = status.ToString();
                if (!_active.TryGetValue(item.Id, out var transfer)) return Task.CompletedTask;
                transfer.RequestedStatus = status;
                transfer.Stop.Cancel();
                return transfer.Finished.Task;
            }
        }

        public void PauseAll(IList<DownloadItem> downloads)
        {
            lock (_gate)
            {
                _queue.Clear();
                foreach (var item in downloads.Where(i => i.Status == DownloadStatus.Downloading))
                    PauseDownload(item);
            }
        }

        public void StopQueue(IList<DownloadItem> downloads) => PauseAll(downloads);

        public void StartQueue(IList<DownloadItem> downloads)
        {
            lock (_gate)
            {
                _queue.Clear();
                foreach (var item in downloads.Where(i => i.Status is DownloadStatus.Pending or DownloadStatus.Paused))
                {
                    item.Status = DownloadStatus.Pending;
                    _queue.Enqueue(item);
                }
                PumpQueue();
            }
        }

        private void PumpQueue()
        {
            while (_active.Count < Math.Max(1, Settings.MaxSimultaneousDownloads) && _queue.TryDequeue(out var next))
                if (next.Status == DownloadStatus.Pending) _ = StartDownloadAsync(next);
        }

        public Task ShutdownAsync()
        {
            lock (_gate)
            {
                _queue.Clear();
                return Task.WhenAll(_active.Values.Select(t => t.RequestedStatus == DownloadStatus.Canceled
                    ? t.Finished.Task : StopAsync(t.Item, DownloadStatus.Paused)));
            }
        }

        private async Task RunAsync(Transfer transfer)
        {
            var item = transfer.Item;
            var token = transfer.Stop.Token;
            Exception? failure = null;
            try
            {
                token.ThrowIfCancellationRequested();
                await (item.Kind switch
                {
                    DownloadKind.Torrent => DownloadTorrentAsync(item, token),
                    DownloadKind.Video => DownloadVideoAsync(item, token),
                    _ => DownloadHttpAsync(item, token)
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { failure = ex; }

            lock (_gate)
            {
                item.Status = transfer.RequestedStatus ?? (failure == null ? DownloadStatus.Completed : DownloadStatus.Failed);
                item.ErrorMessage = item.Status == DownloadStatus.Failed ? failure!.Message : string.Empty;
                item.StatusDetail = item.Status == DownloadStatus.Failed ? CategorizeError(failure!) : item.Status.ToString();
                _active.Remove(item.Id);
                transfer.Stop.Dispose();
                transfer.Finished.TrySetResult();
                PumpQueue();
            }

            ReportStatus($"{item.FileName} — {item.StatusDetail}");
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted) return;
            await dispatcher.InvokeAsync(() =>
            {
                if (item.Status == DownloadStatus.Completed)
                    NotificationService.Instance.ShowCompletion("Download Complete", item.FileName, item.FilePath);
                else if (item.Status == DownloadStatus.Failed)
                    NotificationService.Instance.ShowError("Download Failed", $"{item.FileName}: {item.StatusDetail}");
            });
        }

        private async Task DownloadTorrentAsync(DownloadItem item, CancellationToken token)
        {
            var service = _torrents.Value;
            var directory = item.TorrentDirectory ??= Settings.DefaultDownloadFolder;
            var torrent = await service.AddAsync(item.Url, directory, token);
            try
            {
                token.ThrowIfCancellationRequested();
                await service.StartAsync(torrent.InfoHash);
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    item.FileName = torrent.Name;
                    item.StatusDetail = torrent.StatusText;
                    item.TotalBytes = torrent.TotalBytes;
                    item.DownloadedBytes = (long)(torrent.Progress * torrent.TotalBytes / 100);
                    ReportProgress(item.Progress);
                    if (torrent.Status == TorrentDownloadStatus.Error)
                        throw new InvalidOperationException(torrent.StatusMessage);
                    if (torrent.CompletedDate.HasValue || torrent.Status is TorrentDownloadStatus.Seeding or TorrentDownloadStatus.Completed)
                    {
                        item.DownloadedBytes = item.TotalBytes;
                        item.FilePath = Path.Combine(directory, Path.GetFileName(torrent.Name));
                        return;
                    }
                    await Task.Delay(500, token);
                }
            }
            finally
            {
                // Release the hash so a resumed job can be added again. Keep the payload.
                await service.RemoveAsync(torrent.InfoHash, deleteFiles: false);
            }
        }

        private async Task DownloadVideoAsync(DownloadItem item, CancellationToken token)
        {
            var video = _createVideoService();
            video.StatusChanged += (_, status) => item.StatusDetail = status;
            video.ProgressChanged += (_, progress) =>
            {
                item.DownloadedBytes = progress.DownloadedBytes;
                if (progress.TotalBytes > 0) item.TotalBytes = progress.TotalBytes;
                ReportProgress(progress.Percentage);
            };
            if (item.NeedsVideoMetadata)
            {
                var info = await video.ExtractInfoAsync(item.Url, token);
                if (!info.IsValid) throw new InvalidOperationException(info.ErrorMessage ?? "Video extraction failed");
                item.FileName = MakeSafeFileName(info.Title) + (item.AudioOnly ? ".mp3" : ".mp4");
                item.FilePath = Path.Combine(item.FilePath, item.FileName);
                item.Description = info.Title;
                item.NeedsVideoMetadata = false;
            }

            var result = await video.DownloadAsync(item.Url, item.FilePath, item.FormatSelector,
                audioOnly: item.AudioOnly, cancellationToken: token);
            if (!result.Success) throw new InvalidOperationException(result.ErrorMessage ?? "Video download failed");
            item.FilePath = result.OutputPath;
            item.FileName = Path.GetFileName(result.OutputPath);
            item.DownloadedBytes = item.TotalBytes = new FileInfo(item.FilePath).Length;
        }

        private async Task DownloadHttpAsync(DownloadItem item, CancellationToken token)
        {
            var coordinator = new DownloadCoordinator { UseRustEngine = false, Credentials = item.Credentials };
            if (File.Exists(item.FilePath) && !item.OverwriteExisting)
                throw new IOException("The destination already exists. Choose a different filename.");
            if (!Guid.TryParse(item.Id, out var jobId))
                throw new InvalidDataException("The saved download ID is invalid.");
            var partial = item.FilePath + "." + jobId.ToString("N") + ".part";
            _activeCoordinators[item.Id] = coordinator;
            var engine = AdaptiveDownloadEngine.Instance;
            var health = DownloadHealthMonitor.Instance;
            engine.RegisterDownload(item.Id);
            health.TrackDownload(item.Id, item.Url);
            try
            {
                coordinator.StatusChanged += (_, phase) => item.StatusDetail = phase;
                var previous = File.Exists(partial) && new FileInfo(partial).Length == item.TotalBytes
                    ? item.Segments : null;
                var previousValidator = item.Validator;
                await coordinator.InitializeAsync(item.Url, partial, Settings.SegmentsPerDownload, token);
                item.TotalBytes = coordinator.TotalSize;
                item.SupportsResume = coordinator.SupportsResume;
                item.Segments = coordinator.Segments.ToList();
                item.SegmentCount = item.Segments.Count;
                item.Validator = coordinator.Validator;
                if (previous != null && item.SupportsResume && previous.Count == item.SegmentCount &&
                    previousValidator != null && previousValidator == item.Validator)
                    foreach (var (current, prior) in item.Segments.Zip(previous))
                        if (current.Start == prior.Start && current.End == prior.End &&
                            prior.Downloaded >= 0 && prior.Downloaded <= current.End - current.Start + 1)
                            current.Downloaded = prior.Downloaded;

                item.DownloadedBytes = coordinator.TotalDownloaded;
                coordinator.ProgressChanged += (_, bytes) =>
                {
                    item.DownloadedBytes = bytes;
                    engine.ReportProgress(item.Id, bytes, item.TotalBytes);
                    health.ReportProgress(item.Id, bytes, item.TotalBytes, item.Segments.Sum(s => s.InstantSpeedBytesPerSec));
                    ReportProgress(item.Progress);
                };
                token.ThrowIfCancellationRequested();
                await coordinator.StartAsync(item.Url, partial);
                using var registration = token.Register(coordinator.PauseAll);
                await coordinator.WaitForCompletionAsync();
                token.ThrowIfCancellationRequested();
                MediaGuard.Validate(partial);
                File.Move(partial, item.FilePath, item.OverwriteExisting);
                item.DownloadedBytes = item.TotalBytes = new FileInfo(item.FilePath).Length;
            }
            finally
            {
                _activeCoordinators.TryRemove(item.Id, out _);
                engine.UnregisterDownload(item.Id);
                health.UntrackDownload(item.Id);
            }
        }

        private void ReportStatus(string message) => StatusChanged?.Invoke(this, message);
        private void ReportProgress(double progress) => ProgressChanged?.Invoke(this, progress);

        /// <summary>
        /// Classifies an exception into a user-friendly error category with detail.
        /// </summary>
        private static string CategorizeError(Exception ex)
        {
            return ex switch
            {
                HttpRequestException httpEx => $"Network error: {httpEx.Message}",
                IOException ioEx when ioEx.Message.Contains("space", StringComparison.OrdinalIgnoreCase)
                    => "Disk error: Not enough disk space",
                IOException ioEx when ioEx.Message.Contains("denied", StringComparison.OrdinalIgnoreCase)
                    => $"Disk error: Access denied — {ioEx.Message}",
                IOException ioEx => $"Disk error: {ioEx.Message}",
                UnauthorizedAccessException => "Permission error: Access denied to file or directory",
                TaskCanceledException => "Download timed out",
                UriFormatException => "Invalid URL format",
                _ => $"Error: {ex.Message}"
            };
        }

        private static string GetFileNameFromUrl(string url)
        {
            try
            {
                var uri = new Uri(url);
                var fileName = Path.GetFileName(uri.LocalPath);
                if (!string.IsNullOrEmpty(fileName) && fileName != "/")
                    return MakeSafeFileName(fileName);
            }
            catch (UriFormatException)
            {
                // Malformed URL — fall through to default
            }

            return $"download_{DateTime.Now:yyyyMMdd_HHmmss}";
        }

        private static string MakeSafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var safeName = new string(name.Where(c => !invalid.Contains(c)).ToArray());
            safeName = safeName[..Math.Min(safeName.Length, 140)].Trim().TrimEnd('.');
            return string.IsNullOrWhiteSpace(safeName) ? "download" : safeName;
        }
    }
}
