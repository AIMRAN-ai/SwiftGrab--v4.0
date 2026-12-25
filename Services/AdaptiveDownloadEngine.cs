using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Smart adaptive engine that monitors system resources and network conditions in real-time,
    /// dynamically adjusting download parameters (buffer sizes, concurrency, chunk allocation)
    /// to maximize throughput while preventing UI freezes and resource exhaustion.
    /// </summary>
    public sealed class AdaptiveDownloadEngine : IDisposable
    {
        private static readonly Lazy<AdaptiveDownloadEngine> _instance = new(() => new AdaptiveDownloadEngine());
        public static AdaptiveDownloadEngine Instance => _instance.Value;

        private readonly System.Threading.Timer _monitorTimer;
        private readonly ConcurrentDictionary<string, DownloadTelemetry> _activeTelemetry = new();
        private readonly object _lock = new();

        // ── Rolling speed window ──
        private readonly Queue<SpeedSample> _globalSpeedSamples = new();
        private const int MaxSpeedSamples = 30; // 30 samples × 500ms = 15 seconds window

        // ── System metrics ──
        private double _cpuUsagePercent;
        private long _availableMemoryBytes;
        private double _networkThroughputBytesPerSec;
        private int _activeDownloadCount;
        private bool _isDisposed;

        // ── Adaptive parameters (outputs) ──

        /// <summary>
        /// Recommended buffer size in bytes, dynamically adjusted based on throughput.
        /// Range: 64 KB (slow connections) to 2 MB (fast connections).
        /// </summary>
        public int RecommendedBufferSize { get; private set; } = 512 * 1024;

        /// <summary>
        /// Recommended maximum concurrent downloads based on CPU and network load.
        /// </summary>
        public int RecommendedMaxConcurrent { get; private set; } = 3;

        /// <summary>
        /// Current system CPU usage percentage (0-100).
        /// </summary>
        public double CpuUsagePercent => _cpuUsagePercent;

        /// <summary>
        /// Current global network throughput across all active downloads in bytes/sec.
        /// </summary>
        public double GlobalThroughputBytesPerSec => _networkThroughputBytesPerSec;

        /// <summary>
        /// Smoothed average speed over the rolling window in bytes/sec.
        /// </summary>
        public double SmoothedSpeedBytesPerSec { get; private set; }

        /// <summary>
        /// Number of currently active downloads being monitored.
        /// </summary>
        public int ActiveDownloadCount => _activeDownloadCount;

        /// <summary>
        /// Whether the system is under high load (CPU > 80% or memory pressure).
        /// </summary>
        public bool IsSystemUnderPressure { get; private set; }

        /// <summary>
        /// Raised when the engine detects conditions requiring parameter adjustment.
        /// </summary>
        public event EventHandler<AdaptiveAdjustmentEventArgs>? AdjustmentRecommended;

        /// <summary>
        /// Raised when a download stall is detected (no progress for > 10 seconds).
        /// </summary>
        public event EventHandler<string>? StallDetected;

        private AdaptiveDownloadEngine()
        {
            _monitorTimer = new System.Threading.Timer(MonitorTick, null, TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(500));
        }

        /// <summary>
        /// Registers a download for adaptive monitoring. Call when a download starts.
        /// </summary>
        public void RegisterDownload(string downloadId)
        {
            _activeTelemetry.TryAdd(downloadId, new DownloadTelemetry());
            Interlocked.Increment(ref _activeDownloadCount);
        }

        /// <summary>
        /// Unregisters a download from monitoring. Call when a download completes/cancels.
        /// </summary>
        public void UnregisterDownload(string downloadId)
        {
            if (_activeTelemetry.TryRemove(downloadId, out _))
            {
                Interlocked.Decrement(ref _activeDownloadCount);
            }
        }

        /// <summary>
        /// Reports bytes downloaded for a specific download, used for throughput calculation.
        /// </summary>
        public void ReportProgress(string downloadId, long bytesDownloaded, long totalBytes)
        {
            if (_activeTelemetry.TryGetValue(downloadId, out var telemetry))
            {
                telemetry.ReportBytes(bytesDownloaded, totalBytes);
            }
        }

        /// <summary>
        /// Gets live telemetry snapshot for a specific download.
        /// </summary>
        public DownloadTelemetrySnapshot? GetTelemetry(string downloadId)
        {
            if (_activeTelemetry.TryGetValue(downloadId, out var telemetry))
            {
                return telemetry.GetSnapshot();
            }
            return null;
        }

        /// <summary>
        /// Calculates the optimal buffer size for a given instantaneous speed.
        /// Larger buffers reduce syscall overhead on fast connections.
        /// </summary>
        public static int CalculateOptimalBufferSize(double speedBytesPerSec)
        {
            const int minBuffer = 64 * 1024;       // 64 KB
            const int maxBuffer = 2 * 1024 * 1024;  // 2 MB

            if (speedBytesPerSec <= 0)
                return minBuffer;

            // Target: buffer should hold ~250ms worth of data
            int optimal = (int)(speedBytesPerSec * 0.25);

            // Clamp and round to nearest power of 2
            optimal = Math.Clamp(optimal, minBuffer, maxBuffer);
            return RoundToPowerOfTwo(optimal);
        }

        /// <summary>
        /// Calculates optimal segment count based on file size and current network conditions.
        /// </summary>
        public int CalculateOptimalSegmentCount(long fileSizeBytes, int configuredCount)
        {
            if (fileSizeBytes <= 0) return configuredCount;

            const long oneMB = 1024 * 1024;

            // Very small files: single connection
            if (fileSizeBytes < oneMB) return 1;

            // Small files: limit segments
            if (fileSizeBytes < 10 * oneMB) return Math.Min(2, configuredCount);

            // Under CPU pressure: reduce segments to lower thread overhead
            if (IsSystemUnderPressure)
                return Math.Min(4, configuredCount);

            // Large files on fast connections: use full configured count
            if (SmoothedSpeedBytesPerSec > 5 * oneMB)
                return Math.Min(configuredCount + 2, 16); // Allow extra segments for fast links

            return configuredCount;
        }

        private void MonitorTick(object? state)
        {
            if (_isDisposed) return;

            try
            {
                UpdateCpuUsage();
                UpdateMemoryUsage();
                UpdateNetworkThroughput();
                UpdateAdaptiveParameters();
                DetectStalls();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AdaptiveEngine] Monitor tick error: {ex.Message}");
            }
        }

        private void UpdateCpuUsage()
        {
            try
            {
                // Use GC and thread pool heuristics as a lightweight CPU proxy
                // (avoids PerformanceCounter which requires admin and is slow to initialize)
                var threadPool = ThreadPool.ThreadCount;
                var pendingWork = ThreadPool.PendingWorkItemCount;
                ThreadPool.GetAvailableThreads(out int workerAvail, out int ioAvail);
                ThreadPool.GetMaxThreads(out int workerMax, out int ioMax);

                double workerUtilization = workerMax > 0 ? (1.0 - (double)workerAvail / workerMax) * 100.0 : 0;
                double ioUtilization = ioMax > 0 ? (1.0 - (double)ioAvail / ioMax) * 100.0 : 0;

                // Weighted: worker threads matter more for CPU pressure
                _cpuUsagePercent = workerUtilization * 0.7 + ioUtilization * 0.3;

                // Also factor in GC pressure
                var gcMemory = GC.GetTotalMemory(false);
                var gcInfo = GC.GetGCMemoryInfo();
                if (gcInfo.HighMemoryLoadThresholdBytes > 0)
                {
                    double memPressure = (double)gcMemory / gcInfo.HighMemoryLoadThresholdBytes * 100.0;
                    _cpuUsagePercent = Math.Max(_cpuUsagePercent, memPressure * 0.5);
                }

                _cpuUsagePercent = Math.Clamp(_cpuUsagePercent, 0, 100);
            }
            catch
            {
                // Silently handle — metrics are best-effort
            }
        }

        private void UpdateMemoryUsage()
        {
            try
            {
                var gcInfo = GC.GetGCMemoryInfo();
                _availableMemoryBytes = gcInfo.TotalAvailableMemoryBytes - GC.GetTotalMemory(false);
            }
            catch
            {
                _availableMemoryBytes = long.MaxValue;
            }
        }

        private void UpdateNetworkThroughput()
        {
            double totalSpeed = 0;
            foreach (var kvp in _activeTelemetry)
            {
                var snapshot = kvp.Value.GetSnapshot();
                totalSpeed += snapshot.InstantaneousSpeedBytesPerSec;
            }

            _networkThroughputBytesPerSec = totalSpeed;

            lock (_lock)
            {
                _globalSpeedSamples.Enqueue(new SpeedSample(DateTime.UtcNow, totalSpeed));
                while (_globalSpeedSamples.Count > MaxSpeedSamples)
                    _globalSpeedSamples.Dequeue();

                SmoothedSpeedBytesPerSec = _globalSpeedSamples.Count > 0
                    ? _globalSpeedSamples.Average(s => s.BytesPerSec)
                    : 0;
            }
        }

        private void UpdateAdaptiveParameters()
        {
            var prevBuffer = RecommendedBufferSize;
            var prevConcurrent = RecommendedMaxConcurrent;

            // Buffer size: based on smoothed speed
            RecommendedBufferSize = CalculateOptimalBufferSize(SmoothedSpeedBytesPerSec);

            // Delegate pressure and concurrency decisions to the central AI engine
            // to avoid conflicting recommendations from two independent monitors.
            var aiEngine = SwiftGrabAIEngine.Instance;
            IsSystemUnderPressure = aiEngine.SystemHealthScore < 60 || aiEngine.IsFreezeRiskDetected;
            RecommendedMaxConcurrent = aiEngine.RecommendedMaxConcurrent;

            // Notify if parameters changed
            if (prevBuffer != RecommendedBufferSize || prevConcurrent != RecommendedMaxConcurrent)
            {
                AdjustmentRecommended?.Invoke(this, new AdaptiveAdjustmentEventArgs
                {
                    NewBufferSize = RecommendedBufferSize,
                    NewMaxConcurrent = RecommendedMaxConcurrent,
                    CpuUsage = _cpuUsagePercent,
                    IsUnderPressure = IsSystemUnderPressure
                });
            }
        }

        private void DetectStalls()
        {
            foreach (var kvp in _activeTelemetry)
            {
                var snapshot = kvp.Value.GetSnapshot();
                if (snapshot.IsStalled)
                {
                    StallDetected?.Invoke(this, kvp.Key);
                }
            }
        }

        private static int RoundToPowerOfTwo(int value)
        {
            int power = 1;
            while (power < value) power <<= 1;
            return power;
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _monitorTimer.Dispose();
            _activeTelemetry.Clear();
        }
    }

    /// <summary>
    /// Tracks real-time telemetry for a single download with rolling speed window.
    /// </summary>
    public sealed class DownloadTelemetry
    {
        private readonly Queue<SpeedSample> _speedSamples = new();
        private readonly Stopwatch _lifetimeWatch = Stopwatch.StartNew();
        private readonly object _lock = new();

        private const int RollingWindowSamples = 6; // 6 × 500ms = 3 second window
        private const double StallThresholdSeconds = 10.0;

        private long _lastReportedBytes;
        private long _currentBytes;
        private long _totalBytes;
        private DateTime _lastProgressUtc = DateTime.UtcNow;

        /// <summary>
        /// Reports cumulative bytes downloaded.
        /// </summary>
        public void ReportBytes(long cumulativeBytes, long totalBytes)
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                var delta = cumulativeBytes - _lastReportedBytes;

                if (delta > 0)
                {
                    var elapsed = (now - _lastProgressUtc).TotalSeconds;
                    var instantSpeed = elapsed > 0 ? delta / elapsed : 0;

                    _speedSamples.Enqueue(new SpeedSample(now, instantSpeed));
                    while (_speedSamples.Count > RollingWindowSamples)
                        _speedSamples.Dequeue();

                    _lastProgressUtc = now;
                }

                _lastReportedBytes = cumulativeBytes;
                _currentBytes = cumulativeBytes;
                _totalBytes = totalBytes;
            }
        }

        /// <summary>
        /// Gets a snapshot of the current telemetry state.
        /// </summary>
        public DownloadTelemetrySnapshot GetSnapshot()
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                double instantSpeed = _speedSamples.Count > 0
                    ? _speedSamples.Last().BytesPerSec
                    : 0;

                double rollingAvg = _speedSamples.Count > 0
                    ? _speedSamples.Average(s => s.BytesPerSec)
                    : 0;

                double lifetimeAvg = _lifetimeWatch.Elapsed.TotalSeconds > 0
                    ? _currentBytes / _lifetimeWatch.Elapsed.TotalSeconds
                    : 0;

                double stallSeconds = (now - _lastProgressUtc).TotalSeconds;
                bool isStalled = _currentBytes > 0 && _currentBytes < _totalBytes && stallSeconds > StallThresholdSeconds;

                double etaSeconds = rollingAvg > 0 && _totalBytes > 0
                    ? (_totalBytes - _currentBytes) / rollingAvg
                    : double.MaxValue;

                return new DownloadTelemetrySnapshot
                {
                    InstantaneousSpeedBytesPerSec = instantSpeed,
                    RollingAverageSpeedBytesPerSec = rollingAvg,
                    LifetimeAverageSpeedBytesPerSec = lifetimeAvg,
                    DownloadedBytes = _currentBytes,
                    TotalBytes = _totalBytes,
                    IsStalled = isStalled,
                    StallDurationSeconds = stallSeconds,
                    SmoothedEtaSeconds = etaSeconds,
                    ElapsedSeconds = _lifetimeWatch.Elapsed.TotalSeconds,
                    OptimalBufferSize = AdaptiveDownloadEngine.CalculateOptimalBufferSize(rollingAvg)
                };
            }
        }
    }

    /// <summary>
    /// Immutable snapshot of download telemetry at a point in time.
    /// </summary>
    public record DownloadTelemetrySnapshot
    {
        public double InstantaneousSpeedBytesPerSec { get; init; }
        public double RollingAverageSpeedBytesPerSec { get; init; }
        public double LifetimeAverageSpeedBytesPerSec { get; init; }
        public long DownloadedBytes { get; init; }
        public long TotalBytes { get; init; }
        public bool IsStalled { get; init; }
        public double StallDurationSeconds { get; init; }
        public double SmoothedEtaSeconds { get; init; }
        public double ElapsedSeconds { get; init; }
        public int OptimalBufferSize { get; init; }
    }

    /// <summary>
    /// Event args for adaptive parameter changes.
    /// </summary>
    public class AdaptiveAdjustmentEventArgs : EventArgs
    {
        public int NewBufferSize { get; init; }
        public int NewMaxConcurrent { get; init; }
        public double CpuUsage { get; init; }
        public bool IsUnderPressure { get; init; }
    }

    /// <summary>
    /// Single speed measurement sample for rolling window calculations.
    /// </summary>
    internal readonly record struct SpeedSample(DateTime Timestamp, double BytesPerSec);
}
