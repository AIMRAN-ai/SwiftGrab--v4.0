using SwiftGrab.Models;
using SwiftGrab.Services.RustInterop;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    public class DownloadCoordinator
    {
        private readonly List<DownloadSegment> _segments = new();
        private CancellationTokenSource? _stop;
        private Task _completion = Task.CompletedTask;
        public System.Net.NetworkCredential? Credentials { get; init; }
        public string? Referrer { get; init; }
        public string? UserAgent { get; init; }

        /// <summary>Uses one plain request, for servers that mishandle byte ranges.</summary>
        public bool ForceSingleStream { get; init; }
        public string? Validator { get; private set; }

        /// <summary>What the server says about the file. Used to name downloads whose URL has no useful name.</summary>
        internal string? SuggestedName { get; private set; }
        internal string? MediaType { get; private set; }
        internal Uri? FinalUri { get; private set; }

        /// <summary>
        /// Active Rust engine handle for the current download (0 = not using Rust engine).
        /// </summary>
        private ulong _rustHandle;

        /// <summary>
        /// Completion source for Rust engine downloads, enabling WaitForCompletionAsync support.
        /// </summary>
        private TaskCompletionSource? _rustCompletionSource;

        /// <summary>
        /// Stored Rust event handlers for proper cleanup on pause/cancel.
        /// </summary>
        private EventHandler<RustProgressEventArgs>? _rustProgressHandler;
        private EventHandler<RustDownloadCompletedEventArgs>? _rustCompletedHandler;

        /// <summary>
        /// Whether to prefer the Rust engine for downloads.
        /// Falls back to C# engine if the native DLL is not available.
        /// </summary>
        public bool UseRustEngine { get; set; } = true;

        /// <summary>
        /// Raised whenever any segment's downloaded bytes change.
        /// The event arg contains the aggregated total downloaded across all segments.
        /// </summary>
        public event EventHandler<long>? ProgressChanged;

        /// <summary>
        /// Raised once when all segments have finished downloading.
        /// </summary>
        public event EventHandler? DownloadCompleted;

        /// <summary>
        /// Raised when a segment encounters an error.
        /// </summary>
        public event EventHandler<Exception>? ErrorOccurred;

        /// <summary>
        /// Raised to report download phase changes (e.g. connecting, allocating, starting segments).
        /// </summary>
        public event EventHandler<string>? StatusChanged;

        public IReadOnlyList<DownloadSegment> Segments => _segments;

        /// <summary>
        /// Total file size in bytes as reported by the server HEAD response.
        /// </summary>
        public long TotalSize { get; private set; }

        /// <summary>
        /// Whether the current endpoint supports range requests (resume/segmented download).
        /// </summary>
        public bool SupportsResume { get; private set; }

        public async Task InitializeAsync(string url, string filePath, int segmentCount, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(url))
                throw new ArgumentException("URL is required.", nameof(url));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("File path is required.", nameof(filePath));
            if (segmentCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(segmentCount), "Segment count must be positive.");

            StatusChanged?.Invoke(this, "Checking server capabilities...");

            long size;
            bool supportsRanges;

            // Use Rust engine probe when available to avoid duplicate HEAD requests
            // (the Rust engine's execute_download also probes, but we need size/range info up front)
            if (UseRustEngine && RustDownloadBridge.Instance.IsInitialized)
            {
                var caps = RustDownloadBridge.Instance.CheckCapabilities(url);
                if (caps.Success)
                {
                    size = caps.ContentLength;
                    supportsRanges = caps.SupportsRanges;
                }
                else
                {
                    // Rust probe failed — fall back to C# HEAD request
                    (size, supportsRanges) = await ProbeWithCSharpAsync(url, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                (size, supportsRanges) = await ProbeWithCSharpAsync(url, cancellationToken).ConfigureAwait(false);
            }

            TotalSize = size;
            SupportsResume = supportsRanges && size > 0;

            if (size <= 0)
            {
                StatusChanged?.Invoke(this, "Server did not report file size — using single stream download");
            }

            // Validate disk space before allocating
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
                var driveInfo = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(filePath))!);
                if (size > 0 && driveInfo.AvailableFreeSpace < size)
                {
                    throw new IOException(
                        $"Not enough disk space. Required: {FormatBytes(size)}, Available: {FormatBytes(driveInfo.AvailableFreeSpace)}");
                }
            }

            // Only pre-allocate file for C# engine path — Rust engine handles its own allocation
            if (!(UseRustEngine && RustDownloadBridge.Instance.IsInitialized))
            {
                if (size > 0)
                {
                    StatusChanged?.Invoke(this, "Allocating disk space...");

                    // Use OpenOrCreate to avoid truncating a partially downloaded file on resume
                    await using var fs = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    fs.SetLength(size);
                }
            }

            var effectiveCount = SupportsResume ? (int)Math.Min(segmentCount, size) : 1;

            StatusChanged?.Invoke(this, SupportsResume
                ? $"Server supports resume — using {effectiveCount} segments"
                : "Server does not support resume — using single connection");

            UnsubscribeFromSegments();
            _segments.Clear();

            if (!SupportsResume)
            {
                // A server that ignores Range must receive a full GET even when size is known.
                _segments.Add(new DownloadSegment { Index = 0, Start = 0, End = -1 });
            }
            else
            {
                var segmentSize = size / effectiveCount;
                for (int i = 0; i < effectiveCount; i++)
                {
                    var start = i * segmentSize;
                    var end = (i == effectiveCount - 1) ? size - 1 : start + segmentSize - 1;
                    _segments.Add(new DownloadSegment { Index = i, Start = start, End = end });
                }
            }
        }

        /// <summary>
        /// Probes the server using the C# HTTP client (fallback when Rust engine is unavailable).
        /// Returns (contentLength, supportsRanges).
        /// </summary>
        private async Task<(long Size, bool SupportsRanges)> ProbeWithCSharpAsync(string url, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(SettingsService.Instance?.Settings.ConnectionTimeout ?? 30));
            using var request = SegmentDownloader.CreateRequest(url, Credentials, Referrer, UserAgent);
            if (!ForceSingleStream) request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
            using var response = await Helpers.HttpHelper.SharedClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is System.Net.HttpStatusCode.RequestedRangeNotSatisfiable or System.Net.HttpStatusCode.BadRequest)
                return (0, false);
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            MediaGuard.CheckType(headers.ContentType?.MediaType);
            MediaType = headers.ContentType?.MediaType;
            SuggestedName = headers.ContentDisposition?.FileNameStar ?? headers.ContentDisposition?.FileName;
            FinalUri = response.RequestMessage?.RequestUri;
            Validator = response.Headers.ETag is { IsWeak: false } tag ? tag.ToString() : headers.LastModified?.ToString("R");
            if (response.StatusCode != System.Net.HttpStatusCode.PartialContent)
                return (headers.ContentLength ?? 0, false);
            return headers.ContentRange is { From: 0, To: 0, Length: > 0 } range
                ? (range.Length.Value, true) : (0, false);
        }

        public Task StartAsync(string url, string filePath)
        {
            // Try Rust engine first
            if (UseRustEngine && RustDownloadBridge.Instance.IsInitialized)
            {
                return StartWithRustEngineAsync(url, filePath);
            }

            return StartWithCSharpEngineAsync(url, filePath);
        }

        /// <summary>
        /// Starts download using the Rust native engine with progress routing back to managed events.
        /// Returns a Task that completes when the Rust download finishes.
        /// </summary>
        private Task StartWithRustEngineAsync(string url, string filePath)
        {
            StatusChanged?.Invoke(this, $"Starting download via Rust engine ({_segments.Count} segment{(_segments.Count == 1 ? "" : "s")})...");

            var settings = SettingsService.CurrentSettings;

            var item = new DownloadItem
            {
                Url = url,
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                OverwriteExisting = true,
            };

            var bridge = RustDownloadBridge.Instance;
            _rustHandle = bridge.StartDownload(item, settings);

            if (_rustHandle == 0)
            {
                // Rust engine failed to start — fall back to C# engine
                StatusChanged?.Invoke(this, "Rust engine unavailable — falling back to C# engine");
                return StartWithCSharpEngineAsync(url, filePath);
            }

            _rustCompletionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            // Route native progress to coordinator events
            _rustProgressHandler = (s, e) =>
            {
                if (e.Handle != _rustHandle) return;

                // Update segment progress for UI
                if (_segments.Count > 0)
                {
                    // Distribute downloaded bytes across segments proportionally
                    var perSegment = e.DownloadedBytes / _segments.Count;
                    foreach (var seg in _segments)
                    {
                        seg.Downloaded = Math.Min(perSegment, seg.End - seg.Start + 1);
                    }
                }

                ProgressChanged?.Invoke(this, e.DownloadedBytes);
            };

            _rustCompletedHandler = (s, e) =>
            {
                if (e.Handle != _rustHandle) return;

                CleanupRustEventHandlers();
                _rustHandle = 0;

                if (e.NativeStatus == NativeDownloadStatus.Completed)
                {
                    DownloadCompleted?.Invoke(this, EventArgs.Empty);
                    _rustCompletionSource?.TrySetResult();
                }
                else if (e.NativeStatus == NativeDownloadStatus.Failed)
                {
                    var ex = new InvalidOperationException("Rust engine download failed");
                    ErrorOccurred?.Invoke(this, ex);
                    _rustCompletionSource?.TrySetException(ex);
                }
                else if (e.NativeStatus == NativeDownloadStatus.Canceled)
                {
                    _rustCompletionSource?.TrySetCanceled();
                }
            };

            bridge.ProgressChanged += _rustProgressHandler;
            bridge.DownloadCompleted += _rustCompletedHandler;

            return Task.CompletedTask;
        }

        /// <summary>
        /// Original C# download engine path (fallback when Rust engine is unavailable).
        /// </summary>
        private Task StartWithCSharpEngineAsync(string url, string filePath)
        {
            _stop?.Dispose();
            _stop = new CancellationTokenSource();
            SubscribeToSegments();
            StatusChanged?.Invoke(this, $"Starting {_segments.Count} download segment(s)...");
            _completion = RunSegmentsAsync(url, filePath, _stop);
            return Task.CompletedTask;
        }

        private async Task RunSegmentsAsync(string url, string filePath, CancellationTokenSource stop)
        {
            var downloader = new SegmentDownloader
            {
                Credentials = Credentials, Validator = Validator, Referrer = Referrer, UserAgent = UserAgent
            };
            async Task TransferAsync(DownloadSegment segment)
            {
                try
                {
                    await downloader.DownloadAsync(url, filePath, segment, stop.Token).ConfigureAwait(false);
                }
                catch
                {
                    stop.Cancel();
                    throw;
                }
            }

            try
            {
                await Task.WhenAll(_segments.Select(TransferAsync)).ConfigureAwait(false);
                stop.Token.ThrowIfCancellationRequested();
                if (TotalSize > 0 && TotalDownloaded != TotalSize)
                    throw new InvalidDataException($"Expected {TotalSize} bytes but received {TotalDownloaded}.");
                if (!SupportsResume) _segments[0].End = TotalDownloaded - 1;
                DownloadCompleted?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ErrorOccurred?.Invoke(this, ex);
                throw;
            }
            finally
            {
                UnsubscribeFromSegments();
                Interlocked.CompareExchange(ref _stop, null, stop);
                stop.Dispose();
            }
        }

        /// <summary>
        /// Waits for all segment tasks to finish. Use after StartAsync to detect completion/failure.
        /// Managed completion includes stream disposal and final length checks.
        /// </summary>
        public async Task WaitForCompletionAsync()
        {
            if (_rustCompletionSource is not null)
            {
                await _rustCompletionSource.Task.ConfigureAwait(false);
            }
            else await _completion.ConfigureAwait(false);
        }

        public void PauseAll()
        {
            // Pause Rust engine download if active
            if (_rustHandle > 0 && RustDownloadBridge.Instance.IsInitialized)
            {
                RustDownloadBridge.Instance.PauseDownload(_rustHandle);
                CleanupRustEventHandlers();
                _rustHandle = 0;
                _rustCompletionSource?.TrySetCanceled();
            }

            try { _stop?.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        /// <summary>
        /// Removes Rust engine event handlers to prevent memory leaks and ghost events.
        /// </summary>
        private void CleanupRustEventHandlers()
        {
            var bridge = RustDownloadBridge.Instance;

            if (_rustProgressHandler is not null)
            {
                bridge.ProgressChanged -= _rustProgressHandler;
                _rustProgressHandler = null;
            }

            if (_rustCompletedHandler is not null)
            {
                bridge.DownloadCompleted -= _rustCompletedHandler;
                _rustCompletedHandler = null;
            }
        }

        public long TotalDownloaded => _segments.Sum(s => s.Downloaded);
        public bool IsCompleted => _segments.Count > 0 && _segments.All(s => s.IsCompleted);

        /// <summary>
        /// Starts multiple downloads concurrently, respecting the global max simultaneous limit.
        /// Each download gets its own coordinator lifecycle.
        /// </summary>
        public static async Task StartBatchAsync(
            IReadOnlyList<(string Url, string FilePath)> downloads,
            int maxConcurrent,
            Action<int, long>? onProgress = null,
            Action<int, Exception>? onError = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(downloads);
            if (maxConcurrent <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxConcurrent));

            using var semaphore = new SemaphoreSlim(maxConcurrent, maxConcurrent);
            var tasks = new List<Task>(downloads.Count);

            for (int i = 0; i < downloads.Count; i++)
            {
                var index = i;
                var (url, filePath) = downloads[i];

                tasks.Add(Task.Run(async () =>
                {
                    await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        var coordinator = new DownloadCoordinator();
                        coordinator.ProgressChanged += (_, bytes) => onProgress?.Invoke(index, bytes);
                        coordinator.ErrorOccurred += (_, ex) => onError?.Invoke(index, ex);

                        var segmentCount = SettingsService.CurrentSettings.SegmentsPerDownload;
                        await coordinator.InitializeAsync(url, filePath, segmentCount, cancellationToken).ConfigureAwait(false);
                        await coordinator.StartAsync(url, filePath).ConfigureAwait(false);
                        await coordinator.WaitForCompletionAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        semaphore.Release();
                    }
                }, cancellationToken));
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        private void SubscribeToSegments()
        {
            foreach (var segment in _segments)
            {
                segment.PropertyChanged += OnSegmentPropertyChanged;
            }
        }

        private void UnsubscribeFromSegments()
        {
            foreach (var segment in _segments)
            {
                segment.PropertyChanged -= OnSegmentPropertyChanged;
            }
        }

        private void OnSegmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(DownloadSegment.Downloaded))
                return;

            ProgressChanged?.Invoke(this, TotalDownloaded);
        }

        private static string FormatBytes(long bytes) => Helpers.FileTypeHelper.FormatBytes(bytes);
    }
}
