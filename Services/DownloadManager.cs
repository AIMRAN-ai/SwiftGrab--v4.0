using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SwiftGrab.Models;
using SwiftGrab.Services.Engines;
using SwiftGrab.Services.VideoDownload;
using SwiftGrab.Services.VideoExtractors;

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

        private readonly ExternalEngines? _external;

        /// <summary>How long the built-in torrent engine may receive nothing before aria2 takes over.</summary>
        internal TimeSpan TorrentStallTimeout { get; init; } = TimeSpan.FromMinutes(3);

        public DownloadManager(Func<YtDlpService> createVideoService, Lazy<TorrentDownloadService> torrents,
            ExternalEngines? external = null)
        {
            _createVideoService = createVideoService;
            _torrents = torrents;
            _external = external;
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
            string? password = null,
            string? referrer = null,
            string? userAgent = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(url);
            ArgumentException.ThrowIfNullOrWhiteSpace(savePath);
            if (IsTorrentSource(url))
                return AddTorrent(url, savePath, startImmediately);

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new UriFormatException("Only HTTP and HTTPS are supported.");

            var autoName = Directory.Exists(savePath) || Path.EndsInDirectorySeparator(savePath);
            if (autoName) savePath = Path.Combine(savePath, FileNaming.FromUrl(url));

            var item = new DownloadItem
            {
                FileName = Path.GetFileName(savePath),
                FilePath = Path.GetFullPath(savePath),
                Url = url,
                Category = category,
                Description = description,
                AutoName = autoName,
                Referrer = referrer,
                UserAgent = userAgent,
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
            // A site that yt-dlp cannot read still offers the media address found on the page.
            var direct = videoInfo.IsNativeResult;
            var item = new DownloadItem
            {
                Kind = DownloadKind.Video,
                Category = "Video",
                FilePath = UniqueVideoPath(Path.GetFullPath(savePath)),
                Url = videoInfo.PageUrl,
                MediaUrl = direct ? selectedFormat.Url : null,
                Referrer = direct ? videoInfo.PageUrl : null,
                Description = $"{videoInfo.Title} - {selectedFormat.QualityLabel}",
                FormatSelector = direct ? null : VideoQuality.ForFormat(selectedFormat, audioFormatId),
                FormatSort = VideoQuality.Parse(selectedFormat.Height is { } height ? $"{height}p" : null).Sort,
                AudioOnly = selectedFormat.IsAudioOnly,
                AudioFormat = Path.GetExtension(savePath).Equals(".m4a", StringComparison.OrdinalIgnoreCase) ? "m4a" : "mp3",
                ExpectAudio = !selectedFormat.IsVideoOnly || audioFormatId != null,
                TotalBytes = selectedFormat.FileSize ?? 0
            };
            item.FileName = Path.GetFileName(item.FilePath);
            _ = StartDownloadAsync(item);
            return item;
        }

        public DownloadItem AddVideoDownloadFromUrl(string videoUrl, string savePath, string? quality = null,
            string? mediaUrl = null, string? referrer = null, string? title = null)
        {
            var choice = VideoQuality.Parse(quality);
            var item = new DownloadItem
            {
                Kind = DownloadKind.Video, Category = "Video", Url = videoUrl,
                FileName = "Extracting video info...", FilePath = Path.GetFullPath(savePath),
                Description = title ?? "",
                AudioOnly = choice.AudioOnly,
                AudioFormat = choice.AudioFormat,
                FormatSelector = choice.Selector,
                FormatSort = choice.Sort,
                MediaUrl = mediaUrl == videoUrl ? null : mediaUrl,
                Referrer = referrer,
                AutoName = true,
                NeedsVideoMetadata = true
            };
            _ = StartDownloadAsync(item);
            return item;
        }

        /// <summary>Two active videos with the same title must not write to the same file.</summary>
        private string UniqueVideoPath(string path, DownloadItem? self = null)
        {
            lock (_gate)
            {
                var reserved = _active.Values.Where(t => t.Item != self && !t.Item.NeedsVideoMetadata)
                    .Select(t => t.Item.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return FileNaming.Unique(path, media: true, reserved.Contains);
            }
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
                item.Note = null;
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
                item.StatusDetail = item.Status switch
                {
                    DownloadStatus.Failed => CategorizeError(failure!),
                    DownloadStatus.Completed when item.Note != null => $"Completed: {item.Note}",
                    _ => item.Status.ToString()
                };
                // Only a paused job continues with the engine it was using. A retry starts with the best one.
                if (item.Status != DownloadStatus.Paused) item.ActiveEngine = null;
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

        /// <summary>Runs the engines in order and shows which one is working and why the last one stopped.</summary>
        private Task RunEnginesAsync(DownloadItem item, List<DownloadEngine> engines, CancellationToken token) =>
            EngineChain.RunAsync(engines, item.ActiveEngine, (name, reason) =>
            {
                item.ActiveEngine = name;
                item.StatusDetail = reason == null ? $"Starting ({name})..." : $"{reason} Switching to {name}...";
                if (reason != null) ReportStatus($"{item.FileName} — {item.StatusDetail}");
            }, token);

        private void Report(DownloadItem item, TransferProgress progress)
        {
            item.DownloadedBytes = progress.Downloaded;
            if (progress.Total > 0) item.TotalBytes = progress.Total;
            ReportProgress(item.Progress);
        }

        // ------------------------------------------------------------------ torrents

        private async Task DownloadTorrentAsync(DownloadItem item, CancellationToken token)
        {
            var directory = item.TorrentDirectory ??= Settings.DefaultDownloadFolder;
            var source = MagnetLinkParser.WithTrackers(item.Url, DefaultTrackers);
            const string builtIn = "built-in torrent engine";
            var engines = new List<DownloadEngine>();
            if (_external?.HasAria2 == true)
            {
                engines.Add(new(builtIn, t => MonoTorrentAsync(item, source, directory, TorrentStallTimeout, t)));
                engines.Add(new("aria2", t => Aria2TorrentAsync(item, source, directory, t)));
                // Neither engine found peers. Keep waiting: a seeder may come online later.
                engines.Add(new(builtIn + ", waiting for peers", t => MonoTorrentAsync(item, source, directory, null, t)));
            }
            else engines.Add(new(builtIn, t => MonoTorrentAsync(item, source, directory, null, t)));
            await RunEnginesAsync(item, engines, token).ConfigureAwait(false);
        }

        private static readonly IReadOnlyList<string> DefaultTrackers = new TorrentSettings().AdditionalTrackers;

        private async Task MonoTorrentAsync(DownloadItem item, string source, string directory, TimeSpan? stallTimeout,
            CancellationToken token)
        {
            var service = _torrents.Value;
            var torrent = await service.AddAsync(source, directory, token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                await service.StartAsync(torrent.InfoHash).ConfigureAwait(false);
                var lastChange = System.Diagnostics.Stopwatch.StartNew();
                var lastState = (0d, 0L);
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
                    var state = (torrent.Progress, torrent.TotalBytes);
                    if (state != lastState || torrent.Status == TorrentDownloadStatus.Checking)
                    {
                        lastState = state;
                        lastChange.Restart();
                    }
                    else if (lastChange.Elapsed > stallTimeout)
                        throw new TimeoutException($"No data for {stallTimeout.Value.TotalMinutes:0.#} minutes.");
                    await Task.Delay(500, token).ConfigureAwait(false);
                }
            }
            finally
            {
                // Release the hash so a resumed job can be added again. Keep the payload.
                await service.RemoveAsync(torrent.InfoHash, deleteFiles: false).ConfigureAwait(false);
            }
        }

        private async Task Aria2TorrentAsync(DownloadItem item, string source, string directory, CancellationToken token)
        {
            var name = await _external!.Aria2TorrentAsync(source, directory, TimeSpan.FromMinutes(10),
                Settings.MaxDownloadSpeedKBps, progress =>
                {
                    Report(item, progress);
                    item.StatusDetail = $"Downloading with aria2 ({progress.Peers} peers)";
                }, token).ConfigureAwait(false);
            if (name != null) item.FileName = name;
            item.FilePath = name == null ? directory : Path.Combine(directory, name);
            if (item.TotalBytes > 0) item.DownloadedBytes = item.TotalBytes;
        }

        // ------------------------------------------------------------------ videos

        private async Task DownloadVideoAsync(DownloadItem item, CancellationToken token)
        {
            var started = DateTime.UtcNow;
            var video = CreateVideoService(item);
            var options = new VideoOptions(item.FormatSort, item.AudioFormat, item.ExpectAudio, item.Referrer);
            var media = item.MediaUrl;

            var engines = new List<DownloadEngine>
            {
                new("yt-dlp", t => YtDlpAsync(item, video, item.Url, item.FormatSelector, options, t)),
                new("updated yt-dlp", async t =>
                {
                    item.StatusDetail = "Checking for a newer yt-dlp...";
                    if (!await video.RefreshToolAsync(started, t).ConfigureAwait(false))
                        throw new InvalidOperationException("No newer yt-dlp is available.");
                    await YtDlpAsync(item, video, item.Url, item.FormatSelector, options, t).ConfigureAwait(false);
                })
            };
            if (media != null) engines.AddRange(MediaEngines(item, video, media, options));
            // Reading the page HTML helps small sites. Large platforms would only yield previews or adverts.
            else if (!Views.AddUrlDialog.IsVideoLink(item.Url))
                engines.Add(new("page scan", async t =>
                {
                    item.StatusDetail = "Looking for video on the page...";
                    var info = await new GenericVideoExtractor().ExtractAsync(item.Url, t).ConfigureAwait(false);
                    t.ThrowIfCancellationRequested();
                    var found = info.HlsManifestUrl ?? info.DashManifestUrl ?? info.GetBestCombinedFormat()?.Url;
                    if (string.IsNullOrEmpty(found)) throw new InvalidOperationException(info.ErrorMessage ?? "No video found on the page.");
                    if (item.Description.Length == 0) item.Description = info.Title;
                    await EngineChain.RunAsync(MediaEngines(item, video, found, options with { Referrer = item.Url }), null,
                        (name, _) => item.StatusDetail = $"Downloading ({name})...", t).ConfigureAwait(false);
                }));
            await RunEnginesAsync(item, engines, token).ConfigureAwait(false);
        }

        private YtDlpService CreateVideoService(DownloadItem item)
        {
            var video = _createVideoService();
            video.StatusChanged += (_, status) => item.StatusDetail = status;
            video.ProgressChanged += (_, progress) =>
            {
                item.DownloadedBytes = progress.DownloadedBytes;
                if (progress.TotalBytes > 0) item.TotalBytes = progress.TotalBytes;
                ReportProgress(progress.Percentage);
            };
            return video;
        }

        /// <summary>Ways to save a media address directly, without the page it came from.</summary>
        private List<DownloadEngine> MediaEngines(DownloadItem item, YtDlpService video, string media, VideoOptions options)
        {
            var engines = new List<DownloadEngine>
            {
                // The chosen format IDs belong to the page, so select by quality here.
                new("captured media", t => YtDlpAsync(item, video, media, item.AudioOnly ? "ba/b" : VideoQuality.WithAudio, options, t))
            };
            var manifest = Uri.TryCreate(media, UriKind.Absolute, out var uri) &&
                Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".m3u8" or ".mpd";
            if (_external?.HasFFmpeg == true && (manifest || item.AudioOnly))
                engines.Add(new("FFmpeg", async t =>
                {
                    ResolveVideoName(item, null);
                    var temporary = PartialPath(item) + Path.GetExtension(item.FilePath);
                    try
                    {
                        await _external.FFmpegStreamAsync(new TransferRequest(media, temporary)
                        {
                            Referrer = options.Referrer, UserAgent = item.UserAgent
                        }, item.AudioOnly, progress => Report(item, progress), t).ConfigureAwait(false);
                        await PublishVideoAsync(item, video, temporary, item.FilePath, t).ConfigureAwait(false);
                    }
                    finally { TryDelete(temporary); }
                }));
            if (!manifest && !item.AudioOnly)
                engines.Add(new("direct file", async t =>
                {
                    ResolveVideoName(item, null);
                    try
                    {
                        var file = await FetchHttpAsync(item, media, options.Referrer, resumeWith: null, null, t).ConfigureAwait(false);
                        var extension = Path.GetExtension(uri?.AbsolutePath ?? "").ToLowerInvariant();
                        await PublishVideoAsync(item, video, file, extension is ".webm" or ".mkv" or ".mov"
                            ? Path.ChangeExtension(item.FilePath, extension) : item.FilePath, t).ConfigureAwait(false);
                    }
                    // A dead link here says nothing about the remaining engines.
                    catch (Exception ex) when (ex is HttpRequestException or WebPageException) { throw new InvalidOperationException(ex.Message, ex); }
                }));
            return engines;
        }

        private async Task PublishVideoAsync(DownloadItem item, YtDlpService video, string file, string target, CancellationToken token)
        {
            Publish(item, file, target);
            if (!item.AudioOnly && item.ExpectAudio)
                item.Note = await video.CheckSavedVideoAsync(item.FilePath, token).ConfigureAwait(false);
        }

        private void ResolveVideoName(DownloadItem item, string? title)
        {
            if (!item.NeedsVideoMetadata) return;
            var name = !string.IsNullOrWhiteSpace(title) ? title
                : !string.IsNullOrWhiteSpace(item.Description) ? item.Description : "video";
            var extension = item.AudioOnly ? "." + item.AudioFormat : ".mp4";
            var path = UniqueVideoPath(Path.Combine(item.FilePath, FileNaming.MakeSafe(name) + extension), item);
            item.FilePath = path;
            item.FileName = Path.GetFileName(path);
            item.Description = name;
            item.NeedsVideoMetadata = false;
        }

        private async Task YtDlpAsync(DownloadItem item, YtDlpService video, string url, string? selector, VideoOptions options,
            CancellationToken token)
        {
            if (item.NeedsVideoMetadata)
            {
                var info = await video.ExtractInfoAsync(url, token, options.Referrer).ConfigureAwait(false);
                if (!info.IsValid) throw new InvalidOperationException(info.ErrorMessage ?? "Video extraction failed");
                // A media address has a technical name. The page title is better.
                ResolveVideoName(item, url == item.MediaUrl && item.Description.Length > 0 ? null : info.Title);
            }

            var result = await video.DownloadAsync(url, item.FilePath, selector,
                audioOnly: item.AudioOnly, cancellationToken: token, options: options).ConfigureAwait(false);
            if (!result.Success)
            {
                var message = result.ErrorMessage ?? "Video download failed";
                throw result.FailureReason == nameof(YtDlpFailureKind.DrmProtected) ||
                    message.Contains("disk space", StringComparison.OrdinalIgnoreCase)
                    ? new FinalDownloadException(message) : new InvalidOperationException(message);
            }
            item.Note = result.Note;
            item.FilePath = result.OutputPath;
            item.FileName = Path.GetFileName(result.OutputPath);
            item.DownloadedBytes = item.TotalBytes = new FileInfo(item.FilePath).Length;
        }

        // ------------------------------------------------------------------ files

        private async Task DownloadHttpAsync(DownloadItem item, CancellationToken token)
        {
            if (File.Exists(item.FilePath) && !item.OverwriteExisting && !item.AutoName)
                throw new IOException("The destination already exists. Choose a different filename.");
            try
            {
                var file = await FetchHttpAsync(item, item.Url, item.Referrer, item.ActiveEngine,
                    name => item.ActiveEngine = name, token).ConfigureAwait(false);
                Publish(item, file, item.FilePath);
            }
            catch (WebPageException page) when (!token.IsCancellationRequested)
            {
                // The link leads to a page. It may be a video page on a site we do not know by name.
                var (path, name, category) = (item.FilePath, item.FileName, item.Category);
                try
                {
                    var video = CreateVideoService(item);
                    var choice = VideoQuality.Parse(null);
                    item.StatusDetail = "The link is a web page. Looking for a video...";
                    item.FilePath = Path.GetDirectoryName(path)!;
                    item.NeedsVideoMetadata = true;
                    await YtDlpAsync(item, video, item.Url, choice.Selector, new VideoOptions(choice.Sort, Referrer: item.Referrer), token)
                        .ConfigureAwait(false);
                    item.Kind = DownloadKind.Video;
                    item.Category = "Video";
                    TryDelete(PartialPath(item));
                }
                catch (Exception)
                {
                    (item.FilePath, item.FileName, item.Category, item.NeedsVideoMetadata) = (path, name, category, false);
                    token.ThrowIfCancellationRequested();
                    throw page;
                }
            }
        }

        /// <summary>Unfinished data is named after the job, so renaming or duplicate names cannot mix up two downloads.</summary>
        private static string PartialPath(DownloadItem item)
        {
            if (!Guid.TryParse(item.Id, out var id)) throw new InvalidDataException("The saved download ID is invalid.");
            var directory = item.NeedsVideoMetadata ? item.FilePath : Path.GetDirectoryName(item.FilePath)!;
            return Path.Combine(directory, $"SwiftGrab-{id:N}.part");
        }

        /// <summary>Downloads a file with whichever engine succeeds and returns the path of the unpublished data.</summary>
        private async Task<string> FetchHttpAsync(DownloadItem item, string url, string? referrer, string? resumeWith,
            Action<string>? remember, CancellationToken token)
        {
            var partial = PartialPath(item);
            Directory.CreateDirectory(Path.GetDirectoryName(partial)!);
            // Continue downloads that an earlier version left unfinished.
            var legacy = item.FilePath + "." + Guid.Parse(item.Id).ToString("N") + ".part";
            if (!File.Exists(partial) && File.Exists(legacy)) File.Move(legacy, partial);

            // Each engine has its own file. They do not understand each other's unfinished data.
            string aria2 = partial + ".aria2.part", single = partial + ".single.part", curl = partial + ".curl.part";
            var finished = partial;
            TransferRequest Request(string output) => new(url, output)
            {
                Referrer = referrer, UserAgent = item.UserAgent, Credentials = item.Credentials,
                Connections = Settings.SegmentsPerDownload, SpeedLimitKBps = Settings.MaxDownloadSpeedKBps
            };
            async Task External(Func<TransferRequest, Action<TransferProgress>, CancellationToken, Task> run, string output, CancellationToken t)
            {
                await run(Request(output), progress => Report(item, progress), t).ConfigureAwait(false);
                MediaGuard.Validate(output);
                finished = output;
            }

            var engines = new List<DownloadEngine> { new("multi-connection", t => SegmentedAsync(item, url, referrer, partial, false, t)) };
            if (_external?.HasAria2 == true) engines.Add(new("aria2", t => External(_external.Aria2HttpAsync, aria2, t)));
            engines.Add(new("single connection", async t =>
            {
                await SegmentedAsync(item, url, referrer, single, true, t).ConfigureAwait(false);
                finished = single;
            }));
            if (_external?.HasCurl == true) engines.Add(new("curl", t => External(_external.CurlAsync, curl, t)));

            await EngineChain.RunAsync(engines, resumeWith, (name, reason) =>
            {
                remember?.Invoke(name);
                if (reason == null) return;
                item.StatusDetail = $"{reason} Switching to {name}...";
                ReportStatus($"{item.FileName} — {item.StatusDetail}");
            }, token).ConfigureAwait(false);

            // Keep unfinished data until something succeeds, so a retry can still resume.
            foreach (var leftover in new[] { partial, aria2, aria2 + ".aria2", single, curl })
                if (leftover != finished) TryDelete(leftover);
            return finished;
        }

        private async Task SegmentedAsync(DownloadItem item, string url, string? referrer, string partial, bool single, CancellationToken token)
        {
            while (true)
            {
                var before = item.DownloadedBytes;
                try
                {
                    await SegmentedOnceAsync(item, url, referrer, partial, single, token).ConfigureAwait(false);
                    return;
                }
                // A dropped connection on a resumable file is not an engine fault. Continue while each round gets further.
                catch (Exception ex) when (!single && !token.IsCancellationRequested && item.SupportsResume &&
                    item.DownloadedBytes > before && Helpers.RetryPolicy.IsTransient(ex))
                {
                    item.StatusDetail = "Connection lost. Resuming...";
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, Settings.RetryDelaySeconds)), token).ConfigureAwait(false);
                }
            }
        }

        private async Task SegmentedOnceAsync(DownloadItem item, string url, string? referrer, string partial, bool single, CancellationToken token)
        {
            var coordinator = new DownloadCoordinator
            {
                UseRustEngine = false, Credentials = item.Credentials, Referrer = referrer,
                UserAgent = item.UserAgent, ForceSingleStream = single
            };
            _activeCoordinators[item.Id] = coordinator;
            var engine = AdaptiveDownloadEngine.Instance;
            var health = DownloadHealthMonitor.Instance;
            engine.RegisterDownload(item.Id);
            health.TrackDownload(item.Id, url);
            try
            {
                coordinator.StatusChanged += (_, phase) => item.StatusDetail = phase;
                var previous = File.Exists(partial) && new FileInfo(partial).Length == item.TotalBytes
                    ? item.Segments : null;
                var previousValidator = item.Validator;
                await coordinator.InitializeAsync(url, partial, Settings.SegmentsPerDownload, token);
                if (item.AutoName && item.Kind == DownloadKind.Http)
                {
                    item.FileName = FileNaming.Improve(item.FileName, coordinator.SuggestedName, coordinator.FinalUri, coordinator.MediaType);
                    item.FilePath = Path.Combine(Path.GetDirectoryName(item.FilePath)!, item.FileName);
                }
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
                await coordinator.StartAsync(url, partial);
                using var registration = token.Register(coordinator.PauseAll);
                await coordinator.WaitForCompletionAsync();
                token.ThrowIfCancellationRequested();
                MediaGuard.Validate(partial);
            }
            finally
            {
                _activeCoordinators.TryRemove(item.Id, out _);
                engine.UnregisterDownload(item.Id);
                health.UntrackDownload(item.Id);
            }
        }

        /// <summary>Gives finished data its final name. Another file that appeared meanwhile is never replaced.</summary>
        private static void Publish(DownloadItem item, string file, string target)
        {
            while (true)
            {
                if (!item.OverwriteExisting) target = FileNaming.Unique(target);
                try
                {
                    File.Move(file, target, item.OverwriteExisting);
                    break;
                }
                catch (IOException) when (!item.OverwriteExisting && File.Exists(target)) { }
            }
            item.FilePath = target;
            item.FileName = Path.GetFileName(target);
            item.DownloadedBytes = item.TotalBytes = new FileInfo(target).Length;
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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
    }
}
