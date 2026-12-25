using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Central AI Intelligence Engine — the brain of SwiftGrab.
    /// Continuously monitors system resources, network conditions, download health, and UI responsiveness
    /// to make real-time decisions that keep the software fast, stable, and self-healing.
    /// 
    /// Key responsibilities:
    /// • System pulse monitoring (CPU, memory, GC, thread pool)
    /// • Predictive freeze/lag detection with preemptive mitigation
    /// • Network quality scoring and adaptive strategy selection
    /// • Self-healing: auto-GC, thread pool tuning, buffer optimization
    /// • Extension connection watchdog with heartbeat tracking
    /// • Download queue optimization and priority routing
    /// </summary>
    public sealed class SwiftGrabAIEngine : IDisposable
    {
        private static readonly Lazy<SwiftGrabAIEngine> _instance = new(() => new SwiftGrabAIEngine());
        public static SwiftGrabAIEngine Instance => _instance.Value;

        private readonly System.Threading.Timer _pulseTimer;
        private readonly System.Threading.Timer _selfHealTimer;
        private readonly Stopwatch _uptimeWatch = Stopwatch.StartNew();
        private readonly ConcurrentQueue<SystemPulse> _pulseHistory = new();
        private readonly ConcurrentDictionary<string, DateTime> _extensionHeartbeats = new();
        private readonly object _lock = new();
        private bool _isDisposed;

        // ── Configuration ──
        private const int PulseIntervalMs = 1000;
        private const int SelfHealIntervalMs = 5000;
        private const int MaxPulseHistory = 60;
        private const double CpuPressureThreshold = 75.0;
        private const double MemoryPressureThresholdMB = 200.0;
        private const int ThreadPoolPressureRatio = 80;
        private const double FrameDropThresholdMs = 50.0;

        // ── Live State ──

        /// <summary>Current system health score (0-100, higher is healthier).</summary>
        public int SystemHealthScore { get; private set; } = 100;

        /// <summary>Current network quality score (0-100, based on throughput stability).</summary>
        public int NetworkQualityScore { get; private set; } = 100;

        /// <summary>True when the engine detects the app may freeze or lag.</summary>
        public bool IsFreezeRiskDetected { get; private set; }

        /// <summary>True when memory is critically low and GC pressure is high.</summary>
        public bool IsMemoryPressureCritical { get; private set; }

        /// <summary>Current recommendation for UI update throttle interval in ms.</summary>
        public int RecommendedUIThrottleMs { get; private set; } = 100;

        /// <summary>Current recommended max concurrent downloads.</summary>
        public int RecommendedMaxConcurrent { get; private set; } = 3;

        /// <summary>How long the engine has been running.</summary>
        public TimeSpan Uptime => _uptimeWatch.Elapsed;

        /// <summary>Latest system pulse snapshot.</summary>
        public SystemPulse LatestPulse { get; private set; } = new();

        /// <summary>Raised when the AI engine takes a self-healing action.</summary>
        public event EventHandler<AIActionEventArgs>? ActionTaken;

        /// <summary>Raised when system health score changes significantly.</summary>
        public event EventHandler<int>? HealthScoreChanged;

        /// <summary>Raised when the AI recommends UI throttling changes.</summary>
        public event EventHandler<int>? UIThrottleChanged;

        private SwiftGrabAIEngine()
        {
            _pulseTimer = new System.Threading.Timer(PulseTick, null, PulseIntervalMs, PulseIntervalMs);
            _selfHealTimer = new System.Threading.Timer(SelfHealTick, null, SelfHealIntervalMs, SelfHealIntervalMs);
        }

        // ── Public API ──────────────────────────────────────────────

        /// <summary>
        /// Records a heartbeat from the browser extension for connection quality tracking.
        /// </summary>
        public void RecordExtensionHeartbeat(string extensionId = "default")
        {
            _extensionHeartbeats[extensionId] = DateTime.UtcNow;
        }

        /// <summary>
        /// Checks if the browser extension has a healthy connection.
        /// </summary>
        public bool IsExtensionConnected(string extensionId = "default")
        {
            if (_extensionHeartbeats.TryGetValue(extensionId, out var lastBeat))
            {
                return (DateTime.UtcNow - lastBeat).TotalSeconds < 30;
            }
            return false;
        }

        /// <summary>
        /// Returns the optimal download strategy based on current system state.
        /// </summary>
        public DownloadStrategyRecommendation GetDownloadStrategy(long fileSizeBytes, string fileCategory)
        {
            var recommendation = new DownloadStrategyRecommendation();
            var engine = AdaptiveDownloadEngine.Instance;

            // Segment count based on file size and system pressure
            recommendation.SegmentCount = engine.CalculateOptimalSegmentCount(
                fileSizeBytes, SettingsService.CurrentSettings.SegmentsPerDownload);

            // Under pressure: reduce segments further
            if (SystemHealthScore < 40)
            {
                recommendation.SegmentCount = Math.Max(1, recommendation.SegmentCount / 2);
                recommendation.ShouldThrottleUI = true;
            }

            // Buffer size based on network quality
            recommendation.BufferSize = engine.RecommendedBufferSize;

            // For video files, prefer larger buffers for smooth streaming
            if (string.Equals(fileCategory, "video", StringComparison.OrdinalIgnoreCase))
            {
                recommendation.BufferSize = Math.Max(recommendation.BufferSize, 512 * 1024);
                recommendation.Priority = DownloadPriority.High;
            }

            // Network quality determines retry aggressiveness
            recommendation.MaxRetries = NetworkQualityScore switch
            {
                > 80 => 3,
                > 50 => 5,
                > 20 => 8,
                _ => 12
            };

            recommendation.RetryDelayMs = NetworkQualityScore switch
            {
                > 80 => 1000,
                > 50 => 2000,
                > 20 => 4000,
                _ => 8000
            };

            return recommendation;
        }

        /// <summary>
        /// Determines the best video quality to download given current conditions.
        /// </summary>
        public int GetRecommendedMaxVideoHeight()
        {
            var speed = AdaptiveDownloadEngine.Instance.SmoothedSpeedBytesPerSec;
            var mbps = speed / (1024.0 * 1024.0) * 8; // Convert to Mbps

            // System under heavy load — cap to prevent UI freezes
            if (SystemHealthScore < 30 || IsFreezeRiskDetected)
                return 720;

            // Network speed-based recommendations
            return mbps switch
            {
                >= 50 => 4320,  // 8K
                >= 25 => 2160,  // 4K
                >= 10 => 1440,  // 2K
                >= 5 => 1080,   // Full HD
                >= 2 => 720,    // HD
                >= 1 => 480,    // SD
                _ => 360        // Low
            };
        }

        /// <summary>
        /// Evaluates whether it's safe to start a new download right now.
        /// </summary>
        public DownloadReadiness EvaluateDownloadReadiness()
        {
            var readiness = new DownloadReadiness { CanStart = true };

            if (SystemHealthScore < 20)
            {
                readiness.CanStart = false;
                readiness.Reason = "System under extreme pressure — wait for recovery";
                return readiness;
            }

            if (IsMemoryPressureCritical)
            {
                readiness.CanStart = false;
                readiness.Reason = "Critical memory pressure — free resources first";
                return readiness;
            }

            var activeCount = AdaptiveDownloadEngine.Instance.ActiveDownloadCount;
            if (activeCount >= RecommendedMaxConcurrent)
            {
                readiness.CanStart = false;
                readiness.Reason = $"Max concurrent downloads reached ({activeCount}/{RecommendedMaxConcurrent})";
                readiness.ShouldQueue = true;
                return readiness;
            }

            if (SystemHealthScore < 50)
            {
                readiness.Warning = "System under moderate load — download may be slower";
            }

            return readiness;
        }

        // ── Pulse Monitoring ────────────────────────────────────────

        private void PulseTick(object? state)
        {
            if (_isDisposed) return;

            try
            {
                var pulse = CaptureSystemPulse();
                LatestPulse = pulse;

                // Keep rolling history
                _pulseHistory.Enqueue(pulse);
                while (_pulseHistory.Count > MaxPulseHistory)
                    _pulseHistory.TryDequeue(out _);

                // Analyze and score
                var previousScore = SystemHealthScore;
                AnalyzeSystemHealth(pulse);
                AnalyzeNetworkQuality();
                AnalyzeFreezeRisk(pulse);
                UpdateUIThrottle(pulse);

                if (Math.Abs(SystemHealthScore - previousScore) >= 10)
                {
                    HealthScoreChanged?.Invoke(this, SystemHealthScore);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AIEngine] Pulse error: {ex.Message}");
            }
        }

        private SystemPulse CaptureSystemPulse()
        {
            ThreadPool.GetAvailableThreads(out int workerAvail, out int ioAvail);
            ThreadPool.GetMaxThreads(out int workerMax, out int ioMax);

            var gcInfo = GC.GetGCMemoryInfo();
            var totalMemory = GC.GetTotalMemory(false);
            var gen0 = GC.CollectionCount(0);
            var gen1 = GC.CollectionCount(1);
            var gen2 = GC.CollectionCount(2);

            double workerUtil = workerMax > 0
                ? (1.0 - (double)workerAvail / workerMax) * 100.0
                : 0;

            double ioUtil = ioMax > 0
                ? (1.0 - (double)ioAvail / ioMax) * 100.0
                : 0;

            return new SystemPulse
            {
                TimestampUtc = DateTime.UtcNow,
                WorkerThreadUtilization = workerUtil,
                IoThreadUtilization = ioUtil,
                PendingWorkItems = (int)Math.Min(ThreadPool.PendingWorkItemCount, int.MaxValue),
                TotalManagedMemoryBytes = totalMemory,
                AvailableMemoryBytes = gcInfo.TotalAvailableMemoryBytes - totalMemory,
                GcGen0Count = gen0,
                GcGen1Count = gen1,
                GcGen2Count = gen2,
                GcPauseTimePercent = gcInfo.PauseTimePercentage,
                ActiveDownloads = AdaptiveDownloadEngine.Instance.ActiveDownloadCount,
                NetworkThroughputBps = AdaptiveDownloadEngine.Instance.GlobalThroughputBytesPerSec,
                SmoothedSpeedBps = AdaptiveDownloadEngine.Instance.SmoothedSpeedBytesPerSec
            };
        }

        private void AnalyzeSystemHealth(SystemPulse pulse)
        {
            int score = 100;

            // CPU/thread pressure
            if (pulse.WorkerThreadUtilization > CpuPressureThreshold) score -= 25;
            else if (pulse.WorkerThreadUtilization > 50) score -= 10;

            // Memory pressure
            double memoryMB = pulse.AvailableMemoryBytes / (1024.0 * 1024.0);
            IsMemoryPressureCritical = memoryMB < 100;

            if (IsMemoryPressureCritical) score -= 30;
            else if (memoryMB < MemoryPressureThresholdMB) score -= 15;

            // GC pressure (frequent Gen2 collections = bad)
            if (pulse.GcPauseTimePercent > 10) score -= 20;
            else if (pulse.GcPauseTimePercent > 5) score -= 10;

            // Thread pool saturation
            if (pulse.PendingWorkItems > 100) score -= 15;
            else if (pulse.PendingWorkItems > 50) score -= 5;

            // Active download load
            var maxConcurrent = SettingsService.CurrentSettings.MaxSimultaneousDownloads;
            if (pulse.ActiveDownloads > maxConcurrent) score -= 10;

            SystemHealthScore = Math.Clamp(score, 0, 100);
        }

        private void AnalyzeNetworkQuality()
        {
            var pulseArray = _pulseHistory.ToArray();
            if (pulseArray.Length < 3)
            {
                NetworkQualityScore = 100;
                return;
            }

            int score = 100;

            // Speed stability — check variance in speed samples
            var recentSpeeds = pulseArray.TakeLast(10).Select(p => p.SmoothedSpeedBps).ToArray();
            if (recentSpeeds.Length >= 3 && recentSpeeds.Max() > 0)
            {
                var avg = recentSpeeds.Average();
                var variance = recentSpeeds.Sum(s => (s - avg) * (s - avg)) / recentSpeeds.Length;
                var coeffOfVariation = avg > 0 ? Math.Sqrt(variance) / avg : 0;

                // High variance = unstable connection
                if (coeffOfVariation > 0.8) score -= 30;
                else if (coeffOfVariation > 0.5) score -= 15;
            }

            // Speed trend — is speed declining?
            if (recentSpeeds.Length >= 5)
            {
                var firstHalf = recentSpeeds.Take(recentSpeeds.Length / 2).Average();
                var secondHalf = recentSpeeds.Skip(recentSpeeds.Length / 2).Average();

                if (firstHalf > 0 && secondHalf < firstHalf * 0.5)
                    score -= 20; // Speed dropping fast
            }

            // Health monitor status
            var healthSummary = DownloadHealthMonitor.Instance.CurrentSummary;
            if (healthSummary.CriticalCount > 0) score -= 20;
            else if (healthSummary.WarningCount > 0) score -= 10;

            NetworkQualityScore = Math.Clamp(score, 0, 100);
        }

        private void AnalyzeFreezeRisk(SystemPulse pulse)
        {
            // Predict freeze risk from multiple signals
            bool wasAtRisk = IsFreezeRiskDetected;

            IsFreezeRiskDetected =
                pulse.WorkerThreadUtilization > 90 ||
                pulse.PendingWorkItems > 200 ||
                pulse.GcPauseTimePercent > 15 ||
                (pulse.AvailableMemoryBytes / (1024.0 * 1024.0)) < 50;

            if (IsFreezeRiskDetected && !wasAtRisk)
            {
                ActionTaken?.Invoke(this, new AIActionEventArgs
                {
                    Action = AIAction.FreezePreventionActivated,
                    Reason = $"High freeze risk: threads={pulse.WorkerThreadUtilization:F0}%, " +
                             $"pending={pulse.PendingWorkItems}, GC={pulse.GcPauseTimePercent:F1}%",
                    Severity = AISeverity.Warning
                });
            }
        }

        private void UpdateUIThrottle(SystemPulse pulse)
        {
            int previousThrottle = RecommendedUIThrottleMs;

            // Under normal conditions: 100ms (10 updates/sec)
            // Under moderate load: 200ms (5 updates/sec)
            // Under heavy load: 500ms (2 updates/sec)
            // Freeze risk: 1000ms (1 update/sec)
            RecommendedUIThrottleMs = SystemHealthScore switch
            {
                > 70 => 100,
                > 40 => 200,
                > 20 => 500,
                _ => 1000
            };

            if (previousThrottle != RecommendedUIThrottleMs)
            {
                UIThrottleChanged?.Invoke(this, RecommendedUIThrottleMs);
            }
        }

        // ── Self-Healing ────────────────────────────────────────────

        private int _consecutiveLowHealthTicks;
        private int _lastGen2Count;

        private void SelfHealTick(object? state)
        {
            if (_isDisposed) return;

            try
            {
                var pulse = LatestPulse;

                // Track how long we've been unhealthy
                if (SystemHealthScore < 40)
                    _consecutiveLowHealthTicks++;
                else
                    _consecutiveLowHealthTicks = 0;

                // Self-heal: Force GC when memory pressure is sustained
                if (_consecutiveLowHealthTicks >= 3 && IsMemoryPressureCritical)
                {
                    PerformMemoryRecovery();
                }

                // Self-heal: Adjust max concurrent downloads
                var configuredMax = SettingsService.CurrentSettings.MaxSimultaneousDownloads;
                if (SystemHealthScore < 30)
                {
                    RecommendedMaxConcurrent = Math.Max(1, configuredMax / 3);
                }
                else if (SystemHealthScore < 60)
                {
                    RecommendedMaxConcurrent = Math.Max(1, configuredMax / 2);
                }
                else
                {
                    RecommendedMaxConcurrent = configuredMax;
                }

                // Self-heal: Thread pool tuning under extreme load
                if (pulse.PendingWorkItems > 500 && SystemHealthScore < 20)
                {
                    TuneThreadPool();
                }

                // Monitor for runaway Gen2 GC collections
                var currentGen2 = GC.CollectionCount(2);
                if (currentGen2 - _lastGen2Count > 5)
                {
                    ActionTaken?.Invoke(this, new AIActionEventArgs
                    {
                        Action = AIAction.ExcessiveGCDetected,
                        Reason = $"Gen2 GC spike: {currentGen2 - _lastGen2Count} collections in last {SelfHealIntervalMs}ms",
                        Severity = AISeverity.Warning
                    });
                }
                _lastGen2Count = currentGen2;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[AIEngine] Self-heal error: {ex.Message}");
            }
        }

        private void PerformMemoryRecovery()
        {
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);

            ActionTaken?.Invoke(this, new AIActionEventArgs
            {
                Action = AIAction.MemoryRecovery,
                Reason = $"Memory pressure critical, triggered optimized GC. Health={SystemHealthScore}",
                Severity = AISeverity.Info
            });

            _consecutiveLowHealthTicks = 0;
        }

        private void TuneThreadPool()
        {
            // Increase min threads to prevent starvation
            ThreadPool.GetMinThreads(out int workerMin, out int ioMin);
            var newWorkerMin = Math.Min(workerMin + 4, 64);
            var newIoMin = Math.Min(ioMin + 4, 64);

            if (ThreadPool.SetMinThreads(newWorkerMin, newIoMin))
            {
                ActionTaken?.Invoke(this, new AIActionEventArgs
                {
                    Action = AIAction.ThreadPoolTuned,
                    Reason = $"Increased min threads to worker={newWorkerMin}, IO={newIoMin}",
                    Severity = AISeverity.Info
                });
            }
        }

        /// <summary>
        /// Gets a human-readable status summary for display in the UI status bar.
        /// </summary>
        public string GetStatusSummary()
        {
            var health = SystemHealthScore switch
            {
                > 80 => "Excellent",
                > 60 => "Good",
                > 40 => "Moderate",
                > 20 => "Stressed",
                _ => "Critical"
            };

            var network = NetworkQualityScore switch
            {
                > 80 => "Strong",
                > 50 => "Stable",
                > 20 => "Unstable",
                _ => "Poor"
            };

            return $"System: {health} ({SystemHealthScore}%) | Network: {network} ({NetworkQualityScore}%)";
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _pulseTimer.Dispose();
            _selfHealTimer.Dispose();
        }
    }

    // ── AI Engine Types ─────────────────────────────────────────────

    /// <summary>
    /// Snapshot of system vitals captured every pulse tick.
    /// </summary>
    public sealed record SystemPulse
    {
        public DateTime TimestampUtc { get; init; }
        public double WorkerThreadUtilization { get; init; }
        public double IoThreadUtilization { get; init; }
        public int PendingWorkItems { get; init; }
        public long TotalManagedMemoryBytes { get; init; }
        public long AvailableMemoryBytes { get; init; }
        public int GcGen0Count { get; init; }
        public int GcGen1Count { get; init; }
        public int GcGen2Count { get; init; }
        public double GcPauseTimePercent { get; init; }
        public int ActiveDownloads { get; init; }
        public double NetworkThroughputBps { get; init; }
        public double SmoothedSpeedBps { get; init; }
    }

    /// <summary>
    /// Recommendation for how to configure a new download.
    /// </summary>
    public sealed class DownloadStrategyRecommendation
    {
        public int SegmentCount { get; set; } = 8;
        public int BufferSize { get; set; } = 512 * 1024;
        public int MaxRetries { get; set; } = 3;
        public int RetryDelayMs { get; set; } = 1000;
        public bool ShouldThrottleUI { get; set; }
        public DownloadPriority Priority { get; set; } = DownloadPriority.Normal;
    }

    /// <summary>
    /// Result of checking whether starting a download is advisable right now.
    /// </summary>
    public sealed class DownloadReadiness
    {
        public bool CanStart { get; set; }
        public bool ShouldQueue { get; set; }
        public string? Reason { get; set; }
        public string? Warning { get; set; }
    }

    public enum DownloadPriority
    {
        Low,
        Normal,
        High,
        Critical
    }

    public enum AIAction
    {
        MemoryRecovery,
        ThreadPoolTuned,
        FreezePreventionActivated,
        ExcessiveGCDetected,
        ConnectionRecovered,
        VideoQualityDowngraded,
        SegmentsReduced,
        UIThrottleAdjusted,
        ExtensionReconnected,
        DownloadRerouted
    }

    public enum AISeverity
    {
        Info,
        Warning,
        Critical
    }

    /// <summary>
    /// Event args for AI engine actions.
    /// </summary>
    public sealed class AIActionEventArgs : EventArgs
    {
        public required AIAction Action { get; init; }
        public required string Reason { get; init; }
        public required AISeverity Severity { get; init; }
    }
}
