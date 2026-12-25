using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// AI-powered real-time health monitoring service that watches all active downloads,
    /// detects anomalies (stalls, speed degradation, repeated failures), and automatically
    /// applies corrective actions to keep downloads running without user intervention.
    /// </summary>
    public sealed class DownloadHealthMonitor : IDisposable
    {
        private static readonly Lazy<DownloadHealthMonitor> _instance = new(() => new DownloadHealthMonitor());
        public static DownloadHealthMonitor Instance => _instance.Value;

        private readonly System.Threading.Timer _healthCheckTimer;
        private readonly ConcurrentDictionary<string, DownloadHealthState> _healthStates = new();
        private readonly ConcurrentDictionary<string, int> _errorPatternCounts = new();
        private readonly object _lock = new();
        private bool _isDisposed;

        /// <summary>
        /// How often the health monitor runs its analysis loop.
        /// </summary>
        private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromSeconds(3);

        /// <summary>
        /// If a download makes no progress for this duration, it is considered stalled.
        /// </summary>
        private static readonly TimeSpan StallThreshold = TimeSpan.FromSeconds(20);

        /// <summary>
        /// If speed drops below this fraction of the moving average, trigger a speed alert.
        /// </summary>
        private const double SpeedDegradationRatio = 0.15;

        /// <summary>
        /// Maximum number of consecutive failures before switching recovery strategy.
        /// </summary>
        private const int MaxConsecutiveFailuresBeforeEscalation = 3;

        /// <summary>
        /// Raised when the monitor detects an issue and applies a corrective action.
        /// </summary>
        public event EventHandler<HealthActionEventArgs>? ActionTaken;

        /// <summary>
        /// Raised when a download's health status changes (healthy → warning → critical).
        /// </summary>
        public event EventHandler<HealthStatusChangedEventArgs>? HealthStatusChanged;

        /// <summary>
        /// Overall system health summary for UI display.
        /// </summary>
        public SystemHealthSummary CurrentSummary { get; private set; } = new();

        private DownloadHealthMonitor()
        {
            _healthCheckTimer = new System.Threading.Timer(RunHealthCheck, null, HealthCheckInterval, HealthCheckInterval);
        }

        /// <summary>
        /// Begins monitoring a download. Call when a download starts.
        /// </summary>
        public void TrackDownload(string downloadId, string url)
        {
            _healthStates[downloadId] = new DownloadHealthState
            {
                DownloadId = downloadId,
                Url = url,
                StartedAtUtc = DateTime.UtcNow,
                LastProgressUtc = DateTime.UtcNow,
                Status = HealthStatus.Healthy
            };
        }

        /// <summary>
        /// Stops monitoring a download. Call when a download completes or is removed.
        /// </summary>
        public void UntrackDownload(string downloadId)
        {
            _healthStates.TryRemove(downloadId, out _);
        }

        /// <summary>
        /// Reports real-time progress from the download pipeline.
        /// The monitor uses these data points for anomaly detection.
        /// </summary>
        public void ReportProgress(string downloadId, long downloadedBytes, long totalBytes, double speedBytesPerSec)
        {
            if (!_healthStates.TryGetValue(downloadId, out var state))
                return;

            var now = DateTime.UtcNow;

            // Track speed samples for moving-average anomaly detection
            state.SpeedSamples.Enqueue(speedBytesPerSec);
            while (state.SpeedSamples.Count > 20)
                state.SpeedSamples.Dequeue();

            if (downloadedBytes > state.LastDownloadedBytes)
            {
                state.LastProgressUtc = now;
                state.ConsecutiveStalls = 0;
            }

            state.LastDownloadedBytes = downloadedBytes;
            state.TotalBytes = totalBytes;
            state.LastSpeedBps = speedBytesPerSec;
        }

        /// <summary>
        /// Reports a download error for pattern analysis.
        /// </summary>
        public void ReportError(string downloadId, Exception ex)
        {
            if (!_healthStates.TryGetValue(downloadId, out var state))
                return;

            state.ConsecutiveFailures++;
            state.LastError = ex;
            state.LastErrorUtc = DateTime.UtcNow;

            // Track error patterns across all downloads for systemic issue detection
            var errorKey = ClassifyError(ex);
            _errorPatternCounts.AddOrUpdate(errorKey, 1, (_, count) => count + 1);
        }

        /// <summary>
        /// Reports a successful retry so the monitor can reset failure counters.
        /// </summary>
        public void ReportRecovery(string downloadId)
        {
            if (_healthStates.TryGetValue(downloadId, out var state))
            {
                state.ConsecutiveFailures = 0;
                state.ConsecutiveStalls = 0;
                state.LastError = null;

                if (state.Status != HealthStatus.Healthy)
                {
                    var oldStatus = state.Status;
                    state.Status = HealthStatus.Healthy;
                    HealthStatusChanged?.Invoke(this, new HealthStatusChangedEventArgs
                    {
                        DownloadId = downloadId,
                        OldStatus = oldStatus,
                        NewStatus = HealthStatus.Healthy,
                        Message = "Download recovered"
                    });
                }
            }
        }

        /// <summary>
        /// Gets the current health status for a specific download.
        /// </summary>
        public HealthStatus GetHealthStatus(string downloadId)
        {
            return _healthStates.TryGetValue(downloadId, out var state)
                ? state.Status
                : HealthStatus.Unknown;
        }

        /// <summary>
        /// Gets recommended action for a given error pattern — the "AI" decision engine.
        /// </summary>
        public RecoveryAction GetRecommendedAction(string downloadId, Exception? lastError)
        {
            if (!_healthStates.TryGetValue(downloadId, out var state))
                return RecoveryAction.None;

            // Decision tree based on failure patterns and system state
            var engine = AdaptiveDownloadEngine.Instance;

            // If system is under resource pressure, reduce concurrency first
            if (engine.IsSystemUnderPressure && state.ConsecutiveFailures > 0)
                return RecoveryAction.ReduceConcurrency;

            // If many downloads are failing with the same error, it's systemic
            var errorKey = lastError != null ? ClassifyError(lastError) : "";
            if (_errorPatternCounts.TryGetValue(errorKey, out var globalCount) && globalCount >= 3)
                return RecoveryAction.BackoffAndRetry;

            return state.ConsecutiveFailures switch
            {
                0 => RecoveryAction.None,
                1 => RecoveryAction.RetryImmediately,
                2 => RecoveryAction.RetryWithBackoff,
                >= MaxConsecutiveFailuresBeforeEscalation when lastError is HttpRequestException =>
                    RecoveryAction.ReduceSegments,
                >= MaxConsecutiveFailuresBeforeEscalation => RecoveryAction.BackoffAndRetry,
                _ => RecoveryAction.BackoffAndRetry
            };
        }

        private void RunHealthCheck(object? state)
        {
            if (_isDisposed) return;

            try
            {
                var now = DateTime.UtcNow;
                int healthyCount = 0, warningCount = 0, criticalCount = 0;

                foreach (var kvp in _healthStates)
                {
                    var healthState = kvp.Value;
                    var oldStatus = healthState.Status;

                    AnalyzeHealth(healthState, now);

                    // Track summary counts
                    switch (healthState.Status)
                    {
                        case HealthStatus.Healthy: healthyCount++; break;
                        case HealthStatus.Warning: warningCount++; break;
                        case HealthStatus.Critical: criticalCount++; break;
                    }

                    // Notify on status transitions
                    if (healthState.Status != oldStatus)
                    {
                        HealthStatusChanged?.Invoke(this, new HealthStatusChangedEventArgs
                        {
                            DownloadId = kvp.Key,
                            OldStatus = oldStatus,
                            NewStatus = healthState.Status,
                            Message = healthState.StatusMessage
                        });
                    }

                    // Take automatic corrective actions for critical states
                    if (healthState.Status == HealthStatus.Critical && !healthState.ActionInProgress)
                    {
                        var action = GetRecommendedAction(kvp.Key, healthState.LastError);
                        if (action != RecoveryAction.None)
                        {
                            healthState.ActionInProgress = true;
                            ActionTaken?.Invoke(this, new HealthActionEventArgs
                            {
                                DownloadId = kvp.Key,
                                Action = action,
                                Reason = healthState.StatusMessage
                            });
                        }
                    }
                }

                // Update system summary
                CurrentSummary = new SystemHealthSummary
                {
                    TotalMonitored = _healthStates.Count,
                    HealthyCount = healthyCount,
                    WarningCount = warningCount,
                    CriticalCount = criticalCount,
                    SystemUnderPressure = AdaptiveDownloadEngine.Instance.IsSystemUnderPressure,
                    LastCheckUtc = now
                };

                // Decay global error pattern counts over time
                foreach (var key in _errorPatternCounts.Keys.ToArray())
                {
                    _errorPatternCounts.AddOrUpdate(key, 0, (_, count) => Math.Max(0, count - 1));
                    if (_errorPatternCounts.TryGetValue(key, out var c) && c <= 0)
                        _errorPatternCounts.TryRemove(key, out _);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[HealthMonitor] Check failed: {ex.Message}");
            }
        }

        private void AnalyzeHealth(DownloadHealthState healthState, DateTime now)
        {
            // Check for stall (no progress for StallThreshold)
            var timeSinceProgress = now - healthState.LastProgressUtc;
            if (timeSinceProgress > StallThreshold && healthState.LastDownloadedBytes > 0)
            {
                healthState.ConsecutiveStalls++;
                healthState.Status = healthState.ConsecutiveStalls >= 2
                    ? HealthStatus.Critical
                    : HealthStatus.Warning;
                healthState.StatusMessage = $"No progress for {timeSinceProgress.TotalSeconds:F0}s";
                return;
            }

            // Check for speed degradation
            if (healthState.SpeedSamples.Count >= 5)
            {
                var avgSpeed = healthState.SpeedSamples.Average();
                if (avgSpeed > 0 && healthState.LastSpeedBps < avgSpeed * SpeedDegradationRatio)
                {
                    healthState.Status = HealthStatus.Warning;
                    healthState.StatusMessage = $"Speed degraded to {healthState.LastSpeedBps / 1024:F0} KB/s (avg: {avgSpeed / 1024:F0} KB/s)";
                    return;
                }
            }

            // Check for repeated failures
            if (healthState.ConsecutiveFailures >= MaxConsecutiveFailuresBeforeEscalation)
            {
                healthState.Status = HealthStatus.Critical;
                healthState.StatusMessage = $"{healthState.ConsecutiveFailures} consecutive failures";
                return;
            }

            if (healthState.ConsecutiveFailures > 0)
            {
                healthState.Status = HealthStatus.Warning;
                healthState.StatusMessage = $"{healthState.ConsecutiveFailures} failure(s) — retrying";
                return;
            }

            // All checks passed
            healthState.Status = HealthStatus.Healthy;
            healthState.StatusMessage = "Running normally";
            healthState.ActionInProgress = false;
        }

        private static string ClassifyError(Exception ex)
        {
            return ex switch
            {
                HttpRequestException httpEx when httpEx.StatusCode.HasValue =>
                    $"HTTP_{(int)httpEx.StatusCode}",
                HttpRequestException => "NETWORK",
                IOException ioEx when ioEx.Message.Contains("stall", StringComparison.OrdinalIgnoreCase) =>
                    "STALL",
                IOException => "IO",
                System.Net.Sockets.SocketException => "SOCKET",
                TaskCanceledException => "TIMEOUT",
                _ => "UNKNOWN"
            };
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _healthCheckTimer.Dispose();
            _healthStates.Clear();
            _errorPatternCounts.Clear();
        }
    }

    /// <summary>
    /// Internal state tracked per download for health analysis.
    /// </summary>
    internal sealed class DownloadHealthState
    {
        public string DownloadId { get; init; } = "";
        public string Url { get; init; } = "";
        public DateTime StartedAtUtc { get; init; }
        public DateTime LastProgressUtc { get; set; }
        public DateTime LastErrorUtc { get; set; }
        public long LastDownloadedBytes { get; set; }
        public long TotalBytes { get; set; }
        public double LastSpeedBps { get; set; }
        public int ConsecutiveFailures { get; set; }
        public int ConsecutiveStalls { get; set; }
        public Exception? LastError { get; set; }
        public HealthStatus Status { get; set; } = HealthStatus.Healthy;
        public string StatusMessage { get; set; } = "";
        public bool ActionInProgress { get; set; }
        public Queue<double> SpeedSamples { get; } = new();
    }

    public enum HealthStatus
    {
        Unknown,
        Healthy,
        Warning,
        Critical
    }

    public enum RecoveryAction
    {
        None,
        RetryImmediately,
        RetryWithBackoff,
        ReduceSegments,
        ReduceConcurrency,
        BackoffAndRetry
    }

    public sealed record SystemHealthSummary
    {
        public int TotalMonitored { get; init; }
        public int HealthyCount { get; init; }
        public int WarningCount { get; init; }
        public int CriticalCount { get; init; }
        public bool SystemUnderPressure { get; init; }
        public DateTime LastCheckUtc { get; init; }

        public bool IsAllHealthy => WarningCount == 0 && CriticalCount == 0;
    }

    public sealed class HealthActionEventArgs : EventArgs
    {
        public required string DownloadId { get; init; }
        public required RecoveryAction Action { get; init; }
        public required string Reason { get; init; }
    }

    public sealed class HealthStatusChangedEventArgs : EventArgs
    {
        public required string DownloadId { get; init; }
        public required HealthStatus OldStatus { get; init; }
        public required HealthStatus NewStatus { get; init; }
        public required string Message { get; init; }
    }
}
