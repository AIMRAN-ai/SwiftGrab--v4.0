using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Extensions.Logging;
using SwiftGrab.Models;

namespace SwiftGrab.Services.RustInterop
{
    /// <summary>
    /// High-level managed bridge to the Rust download engine.
    /// Wraps P/Invoke calls and routes native progress callbacks to managed events.
    /// Thread-safe singleton — initialize once at app startup.
    /// Provides graceful fallback to C# engine if Rust DLL is unavailable.
    /// </summary>
    public sealed class RustDownloadBridge : IDisposable
    {
        private static readonly Lazy<RustDownloadBridge> _instance = new(() => new RustDownloadBridge());
        private static ILogger<RustDownloadBridge>? _logger;
        private bool _initialized;
        private bool _disposed;
        private string? _initFailureReason;

        /// <summary>
        /// Prevents the callback delegate from being garbage collected while the native side holds a pointer.
        /// </summary>
        private NativeProgressCallback? _progressCallbackDelegate;

        /// <summary>
        /// Maps native handles to active download items for progress routing.
        /// </summary>
        private readonly ConcurrentDictionary<ulong, DownloadItem> _handleMap = new();

        /// <summary>
        /// Singleton instance.
        /// </summary>
        public static RustDownloadBridge Instance => _instance.Value;

        /// <summary>
        /// Sets the logger instance for diagnostic output.
        /// Call this early from App startup before Initialize().
        /// </summary>
        public static void SetLogger(ILogger<RustDownloadBridge> logger)
        {
            _logger = logger;
        }

        /// <summary>
        /// Whether the Rust engine has been successfully initialized.
        /// </summary>
        public bool IsInitialized => _initialized;

        /// <summary>
        /// If initialization failed, contains the reason for diagnostic purposes.
        /// </summary>
        public string? InitFailureReason => _initFailureReason;

        /// <summary>
        /// Raised when a download's progress is updated from the native engine.
        /// </summary>
        public event EventHandler<RustProgressEventArgs>? ProgressChanged;

        /// <summary>
        /// Raised when a download completes (success, failure, or cancel).
        /// </summary>
        public event EventHandler<RustDownloadCompletedEventArgs>? DownloadCompleted;

        private RustDownloadBridge() { }

        /// <summary>
        /// Initializes the Rust engine with default settings.
        /// Returns true if initialization succeeded or was already done.
        /// </summary>
        public bool Initialize()
        {
            if (_initialized) return true;

            try
            {
                _logger?.LogInformation("Initializing Rust download engine with default settings...");
                var result = NativeMethods.swiftgrab_init();
                if (result != NativeResultCode.Ok)
                {
                    _initFailureReason = $"swiftgrab_init returned {result}";
                    _logger?.LogWarning("Rust engine initialization failed: {Reason}", _initFailureReason);
                    return false;
                }

                RegisterProgressCallback();
                _initialized = true;
                var version = GetVersion();
                _logger?.LogInformation("Rust download engine initialized successfully (v{Version})", version);
                return true;
            }
            catch (DllNotFoundException ex)
            {
                _initFailureReason = "swiftgrab_engine.dll not found";
                _logger?.LogWarning(ex, "Rust engine DLL not found — will use C# download engine");
                return false;
            }
            catch (EntryPointNotFoundException ex)
            {
                _initFailureReason = "swiftgrab_init entry point not found in DLL";
                _logger?.LogWarning(ex, "Rust engine entry point not found — will use C# download engine");
                return false;
            }
            catch (Exception ex)
            {
                _initFailureReason = ex.Message;
                _logger?.LogError(ex, "Unexpected error during Rust engine initialization");
                return false;
            }
        }

        /// <summary>
        /// Initializes the Rust engine with custom configuration including
        /// proxy settings, user agent, worker threads, and DNS cache TTL.
        /// </summary>
        public bool Initialize(AppSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);

            if (_initialized) return true;

            try
            {
                _logger?.LogInformation("Initializing Rust download engine with custom configuration (UserAgent={UA}, Proxy={ProxyEnabled})...",
                    settings.UserAgent, !settings.UseSystemProxy && !string.IsNullOrWhiteSpace(settings.ProxyAddress));

                var config = NativeEngineConfig.CreateDefault();
                config.SetUserAgent(settings.UserAgent);

                // Configure proxy if not using system proxy
                if (!settings.UseSystemProxy && !string.IsNullOrWhiteSpace(settings.ProxyAddress))
                {
                    config.Proxy.Enabled = true;
                    config.Proxy.SetAddress(settings.ProxyAddress);
                    config.Proxy.Port = (ushort)settings.ProxyPort;
                    _logger?.LogDebug("Configured proxy: {Address}:{Port}", settings.ProxyAddress, settings.ProxyPort);
                }

                var result = NativeMethods.swiftgrab_init_with_config(ref config);
                if (result != NativeResultCode.Ok)
                {
                    _initFailureReason = $"swiftgrab_init_with_config returned {result}";
                    _logger?.LogWarning("Rust engine initialization failed: {Reason}", _initFailureReason);
                    return false;
                }

                RegisterProgressCallback();
                _initialized = true;
                var version = GetVersion();
                _logger?.LogInformation("Rust download engine initialized successfully with custom config (v{Version})", version);
                return true;
            }
            catch (DllNotFoundException ex)
            {
                _initFailureReason = "swiftgrab_engine.dll not found";
                _logger?.LogWarning(ex, "Rust engine DLL not found — will use C# download engine");
                return false;
            }
            catch (EntryPointNotFoundException ex)
            {
                _initFailureReason = "swiftgrab_init_with_config entry point not found in DLL";
                _logger?.LogWarning(ex, "Rust engine entry point not found — falling back to default init");
                // Try default init as fallback for older DLL versions
                return Initialize();
            }
            catch (Exception ex)
            {
                _initFailureReason = ex.Message;
                _logger?.LogError(ex, "Unexpected error during Rust engine initialization");
                return false;
            }
        }

        /// <summary>
        /// Probes a URL for extended file info (content length, range support, HTTP/2, ETag, Content-Type).
        /// </summary>
        public FileCapabilities CheckCapabilities(string url)
        {
            if (!_initialized)
                return FileCapabilities.Failed;

            var result = NativeMethods.swiftgrab_check_capabilities(url, out var fileInfo);
            if (result != NativeResultCode.Ok)
                return FileCapabilities.Failed;

            return new FileCapabilities(
                Success: true,
                ContentLength: (long)fileInfo.ContentLength,
                SupportsRanges: fileInfo.SupportsRanges,
                IsHttp2: fileInfo.IsHttp2,
                ETag: fileInfo.GetETag(),
                LastModified: fileInfo.GetLastModified(),
                ContentType: fileInfo.GetContentType());
        }

        /// <summary>
        /// Legacy capability check returning a tuple (backward compatible).
        /// </summary>
        public (bool Success, long ContentLength, bool SupportsRanges) CheckCapabilitiesLegacy(string url)
        {
            var caps = CheckCapabilities(url);
            return (caps.Success, caps.ContentLength, caps.SupportsRanges);
        }

        /// <summary>
        /// Starts a download via the Rust engine. Returns a native handle, or 0 on failure.
        /// The DownloadItem is registered for progress routing.
        /// Returns 0 if engine is not initialized — caller should fall back to C# engine.
        /// </summary>
        public ulong StartDownload(DownloadItem item, AppSettings settings)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(settings);

            if (!_initialized)
            {
                _logger?.LogDebug("Rust engine not initialized — cannot start download. Reason: {Reason}", _initFailureReason ?? "unknown");
                return 0;
            }

            try
            {
                var config = NativeDownloadConfig.CreateDefault();
                config.SegmentCount = (uint)settings.SegmentsPerDownload;
                config.SpeedLimitKBps = (uint)settings.MaxDownloadSpeedKBps;
                config.ConnectionTimeoutSecs = (uint)settings.ConnectionTimeout;
                config.MaxRetries = (uint)settings.RetryAttempts;
                config.RetryDelaySecs = (uint)settings.RetryDelaySeconds;
                config.OverwriteExisting = item.OverwriteExisting;

                _logger?.LogDebug("Starting Rust download: {Url} → {FilePath} ({Segments} segments, {TimeoutSecs}s timeout)",
                    item.Url, item.FilePath, config.SegmentCount, config.ConnectionTimeoutSecs);

                var handle = NativeMethods.swiftgrab_start_download(item.Url, item.FilePath, ref config);

                if (handle > 0)
                {
                    _handleMap[handle] = item;
                    _logger?.LogDebug("Rust download started with handle {Handle}", handle);
                }
                else
                {
                    _logger?.LogWarning("Rust engine failed to start download for {Url}", item.Url);
                }

                return handle;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Unexpected error starting Rust download for {Url}", item.Url);
                return 0;
            }
        }

        /// <summary>
        /// Starts a download with checksum verification after completion.
        /// </summary>
        public ulong StartDownloadWithChecksum(
            DownloadItem item,
            AppSettings settings,
            NativeChecksumAlgorithm algorithm,
            string expectedHash)
        {
            ArgumentNullException.ThrowIfNull(item);
            ArgumentNullException.ThrowIfNull(settings);

            if (!_initialized) return 0;

            var config = NativeDownloadConfig.CreateDefault();
            config.SegmentCount = (uint)settings.SegmentsPerDownload;
            config.SpeedLimitKBps = (uint)settings.MaxDownloadSpeedKBps;
            config.ConnectionTimeoutSecs = (uint)settings.ConnectionTimeout;
            config.MaxRetries = (uint)settings.RetryAttempts;
            config.RetryDelaySecs = (uint)settings.RetryDelaySeconds;
            config.OverwriteExisting = item.OverwriteExisting;
            config.ChecksumAlgorithm = (byte)algorithm;
            config.SetExpectedHash(expectedHash ?? string.Empty);

            var handle = NativeMethods.swiftgrab_start_download(item.Url, item.FilePath, ref config);

            if (handle > 0)
            {
                _handleMap[handle] = item;
            }

            return handle;
        }

        /// <summary>
        /// Pauses an active download.
        /// </summary>
        public bool PauseDownload(ulong handle)
        {
            if (!_initialized || handle == 0) return false;
            return NativeMethods.swiftgrab_pause_download(handle) == NativeResultCode.Ok;
        }

        /// <summary>
        /// Cancels an active download.
        /// </summary>
        public bool CancelDownload(ulong handle)
        {
            if (!_initialized || handle == 0) return false;

            var result = NativeMethods.swiftgrab_cancel_download(handle);
            _handleMap.TryRemove(handle, out _);
            return result == NativeResultCode.Ok;
        }

        /// <summary>
        /// Gets the current progress snapshot for a download.
        /// </summary>
        public NativeDownloadProgress? GetProgress(ulong handle)
        {
            if (!_initialized || handle == 0) return null;

            var result = NativeMethods.swiftgrab_get_progress(handle, out var progress);
            return result == NativeResultCode.Ok ? progress : null;
        }

        /// <summary>
        /// Verifies the integrity of a downloaded file using the specified checksum algorithm.
        /// </summary>
        public ChecksumVerification VerifyChecksum(
            string filePath,
            NativeChecksumAlgorithm algorithm = NativeChecksumAlgorithm.Blake3,
            string? expectedHash = null)
        {
            if (!_initialized)
                return new ChecksumVerification(false, string.Empty, "Engine not initialized");

            try
            {
                var result = NativeMethods.swiftgrab_verify_checksum(
                    filePath, (byte)algorithm, expectedHash, out var checksumResult);

                return result switch
                {
                    NativeResultCode.Ok => new ChecksumVerification(
                        checksumResult.Verified, checksumResult.GetComputedHash(), null),
                    NativeResultCode.ChecksumFailed => new ChecksumVerification(
                        false, checksumResult.GetComputedHash(), "Checksum mismatch"),
                    _ => new ChecksumVerification(false, string.Empty, $"Verification failed: {result}"),
                };
            }
            catch (EntryPointNotFoundException)
            {
                return new ChecksumVerification(false, string.Empty, "Checksum not supported by engine version");
            }
        }

        /// <summary>
        /// Returns the number of active downloads managed by the Rust engine.
        /// </summary>
        public uint GetActiveDownloadCount()
        {
            if (!_initialized) return 0;

            try
            {
                return NativeMethods.swiftgrab_active_download_count();
            }
            catch (EntryPointNotFoundException)
            {
                return (uint)_handleMap.Count;
            }
        }

        /// <summary>
        /// Returns the Rust engine version string.
        /// The native pointer has static (process) lifetime — do NOT call swiftgrab_free_string on it.
        /// </summary>
        public string GetVersion()
        {
            if (!_initialized) return "Not initialized";

            var ptr = NativeMethods.swiftgrab_version();
            return ptr != IntPtr.Zero ? Marshal.PtrToStringUTF8(ptr) ?? "Unknown" : "Unknown";
        }

        /// <summary>
        /// Registers the native progress callback and keeps the delegate reference alive.
        /// </summary>
        private void RegisterProgressCallback()
        {
            _progressCallbackDelegate = OnNativeProgressCallback;
            NativeMethods.swiftgrab_set_progress_callback(_progressCallbackDelegate);
        }

        /// <summary>
        /// Called from the native engine on a background thread.
        /// Routes progress to the registered DownloadItem and raises managed events.
        /// </summary>
        private void OnNativeProgressCallback(ref NativeDownloadProgress progress)
        {
            if (_handleMap.TryGetValue(progress.Handle, out var item))
            {
                // Update the DownloadItem from the native progress
                item.DownloadedBytes = (long)progress.DownloadedBytes;
                item.TotalBytes = (long)progress.TotalBytes;
                item.SupportsResume = progress.SupportsResume;

                // Map native status to managed status
                item.Status = progress.Status switch
                {
                    NativeDownloadStatus.Pending => DownloadStatus.Pending,
                    NativeDownloadStatus.Downloading => DownloadStatus.Downloading,
                    NativeDownloadStatus.Paused => DownloadStatus.Paused,
                    NativeDownloadStatus.Completed => DownloadStatus.Completed,
                    NativeDownloadStatus.Failed => DownloadStatus.Failed,
                    NativeDownloadStatus.Canceled => DownloadStatus.Canceled,
                    _ => DownloadStatus.Failed,
                };

                ProgressChanged?.Invoke(this, new RustProgressEventArgs(
                    progress.Handle,
                    (long)progress.DownloadedBytes,
                    (long)progress.TotalBytes,
                    (long)progress.SpeedBytesPerSec,
                    (int)progress.ActiveSegments));

                // Fire completion event
                if (progress.Status is NativeDownloadStatus.Completed
                    or NativeDownloadStatus.Failed
                    or NativeDownloadStatus.Canceled)
                {
                    _handleMap.TryRemove(progress.Handle, out _);
                    DownloadCompleted?.Invoke(this, new RustDownloadCompletedEventArgs(
                        progress.Handle, item, progress.Status));
                }
            }
        }

        /// <summary>
        /// Shuts down the Rust engine.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_initialized)
            {
                NativeMethods.swiftgrab_shutdown();
                _initialized = false;
            }

            _handleMap.Clear();
        }
    }

    /// <summary>
    /// Extended file capabilities returned from the Rust engine probe.
    /// </summary>
    public sealed record FileCapabilities(
        bool Success,
        long ContentLength,
        bool SupportsRanges,
        bool IsHttp2 = false,
        string ETag = "",
        string LastModified = "",
        string ContentType = "")
    {
        /// <summary>
        /// Represents a failed probe result.
        /// </summary>
        public static FileCapabilities Failed { get; } = new(false, 0, false);
    }

    /// <summary>
    /// Result of a checksum verification operation.
    /// </summary>
    public sealed record ChecksumVerification(
        bool Verified,
        string ComputedHash,
        string? ErrorMessage);

    /// <summary>
    /// Event args for native progress updates.
    /// </summary>
    public sealed class RustProgressEventArgs : EventArgs
    {
        public ulong Handle { get; }
        public long DownloadedBytes { get; }
        public long TotalBytes { get; }
        public long SpeedBytesPerSec { get; }
        public int ActiveSegments { get; }

        public RustProgressEventArgs(ulong handle, long downloadedBytes, long totalBytes, long speedBytesPerSec, int activeSegments)
        {
            Handle = handle;
            DownloadedBytes = downloadedBytes;
            TotalBytes = totalBytes;
            SpeedBytesPerSec = speedBytesPerSec;
            ActiveSegments = activeSegments;
        }
    }

    /// <summary>
    /// Event args for download completion from the native engine.
    /// </summary>
    public sealed class RustDownloadCompletedEventArgs : EventArgs
    {
        public ulong Handle { get; }
        public DownloadItem Item { get; }
        public NativeDownloadStatus NativeStatus { get; }

        public RustDownloadCompletedEventArgs(ulong handle, DownloadItem item, NativeDownloadStatus nativeStatus)
        {
            Handle = handle;
            Item = item;
            NativeStatus = nativeStatus;
        }
    }
}
