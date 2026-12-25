using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// AI-powered orchestrator for real-time browser extension ↔ app communication.
    /// Handles request deduplication, priority queuing, connection quality scoring,
    /// flood protection, and system health telemetry broadcasting.
    /// </summary>
    public sealed class AIBridgeOrchestrator : IDisposable
    {
        private static readonly Lazy<AIBridgeOrchestrator> _instance = new(() => new AIBridgeOrchestrator());
        public static AIBridgeOrchestrator Instance => _instance.Value;

        private readonly ConcurrentDictionary<string, DateTime> _recentUrlFingerprints = new();
        private readonly ConcurrentQueue<BridgeRequest> _priorityQueue = new();
        private readonly System.Threading.Timer _cleanupTimer;
        private readonly System.Threading.Timer _telemetryTimer;
        private bool _isDisposed;

        // ── Connection Quality ──
        private readonly ConcurrentQueue<PingResult> _pingHistory = new();
        private const int MaxPingHistory = 30;

        /// <summary>Connection quality score (0-100).</summary>
        public int ConnectionQualityScore { get; private set; } = 100;

        /// <summary>Average round-trip time for bridge requests in milliseconds.</summary>
        public double AverageLatencyMs { get; private set; }

        private long _floodProtectionRejections;
        /// <summary>Count of requests rejected by flood protection.</summary>
        public long FloodProtectionRejections => _floodProtectionRejections;

        private long _deduplicatedCount;
        /// <summary>Count of duplicate URLs deduplicated.</summary>
        public long DeduplicatedCount => _deduplicatedCount;

        /// <summary>Raised when a duplicate request is blocked.</summary>
        public event EventHandler<string>? DuplicateBlocked;

        /// <summary>Raised when flood protection activates.</summary>
        public event EventHandler<string>? FloodDetected;

        private AIBridgeOrchestrator()
        {
            // Clean old fingerprints every 30 seconds
            _cleanupTimer = new System.Threading.Timer(CleanupFingerprints, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            // Broadcast telemetry every 5 seconds
            _telemetryTimer = new System.Threading.Timer(UpdateTelemetry, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        }

        // ── Request Deduplication ───────────────────────────────────

        /// <summary>
        /// Checks if a download URL has been recently processed (within the dedup window).
        /// Returns true if the request should proceed, false if it's a duplicate.
        /// </summary>
        public bool TryAcceptRequest(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;

            var fingerprint = GenerateFingerprint(url);
            var now = DateTime.UtcNow;

            if (_recentUrlFingerprints.TryGetValue(fingerprint, out var lastSeen))
            {
                // Within 5 seconds → duplicate
                if ((now - lastSeen).TotalSeconds < 5)
                {
                    Interlocked.Increment(ref _deduplicatedCount);
                    DuplicateBlocked?.Invoke(this, url);
                    Debug.WriteLine($"[AIBridge] Duplicate blocked: {url}");
                    return false;
                }
            }

            _recentUrlFingerprints[fingerprint] = now;
            return true;
        }

        // ── Flood Protection ────────────────────────────────────────

        private int _requestsInWindow;
        private DateTime _windowStart = DateTime.UtcNow;
        private const int MaxRequestsPerSecond = 20;

        /// <summary>
        /// Rate-limits incoming requests. Returns true if the request is allowed.
        /// </summary>
        public bool CheckRateLimit()
        {
            var now = DateTime.UtcNow;

            // Reset window every second
            if ((now - _windowStart).TotalSeconds >= 1)
            {
                _requestsInWindow = 0;
                _windowStart = now;
            }

            _requestsInWindow++;

            if (_requestsInWindow > MaxRequestsPerSecond)
            {
                Interlocked.Increment(ref _floodProtectionRejections);
                FloodDetected?.Invoke(this, $"Rate limit exceeded: {_requestsInWindow} requests/sec");
                return false;
            }

            return true;
        }

        // ── Connection Quality Tracking ─────────────────────────────

        /// <summary>
        /// Records a ping result for connection quality analysis.
        /// </summary>
        public void RecordPing(bool success, double latencyMs)
        {
            _pingHistory.Enqueue(new PingResult(DateTime.UtcNow, success, latencyMs));
            while (_pingHistory.Count > MaxPingHistory)
                _pingHistory.TryDequeue(out _);

            // Update AI engine heartbeat
            if (success)
            {
                SwiftGrabAIEngine.Instance.RecordExtensionHeartbeat();
            }
        }

        /// <summary>
        /// Calculates recommended polling interval for the extension based on connection quality.
        /// </summary>
        public int GetRecommendedPollIntervalMs()
        {
            return ConnectionQualityScore switch
            {
                > 80 => 5000,   // Excellent: poll every 5s
                > 50 => 10000,  // Good: 10s
                > 20 => 20000,  // Poor: 20s
                _ => 30000      // Very poor: 30s
            };
        }

        // ── Request Priority Classification ─────────────────────────

        /// <summary>
        /// Classifies a download request priority based on its characteristics.
        /// </summary>
        public static BridgeRequestPriority ClassifyPriority(BrowserDownloadRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            // Video downloads get higher priority (user explicitly clicked)
            if (request.IsVideoPage || request.IsStreaming ||
                string.Equals(request.FileCategory, "video", StringComparison.OrdinalIgnoreCase))
            {
                return BridgeRequestPriority.High;
            }

            // Large files get normal priority
            if (request.FileSize > 100 * 1024 * 1024) // > 100 MB
                return BridgeRequestPriority.Normal;

            // Small files and documents are low priority
            if (string.Equals(request.FileCategory, "document", StringComparison.OrdinalIgnoreCase))
                return BridgeRequestPriority.Low;

            return BridgeRequestPriority.Normal;
        }

        // ── System Health Telemetry for Extension ───────────────────

        /// <summary>
        /// Generates a telemetry snapshot to include in API responses to the extension.
        /// This allows the extension to make smart decisions (throttle requests, show warnings).
        /// </summary>
        public BridgeTelemetry GetTelemetryForExtension()
        {
            var aiEngine = SwiftGrabAIEngine.Instance;
            var healthMonitor = DownloadHealthMonitor.Instance;
            var adaptiveEngine = AdaptiveDownloadEngine.Instance;

            return new BridgeTelemetry
            {
                SystemHealthScore = aiEngine.SystemHealthScore,
                NetworkQualityScore = aiEngine.NetworkQualityScore,
                RecommendedPollIntervalMs = GetRecommendedPollIntervalMs(),
                ActiveDownloads = adaptiveEngine.ActiveDownloadCount,
                MaxConcurrent = aiEngine.RecommendedMaxConcurrent,
                IsFreezeRisk = aiEngine.IsFreezeRiskDetected,
                IsAcceptingDownloads = aiEngine.EvaluateDownloadReadiness().CanStart,
                SpeedBytesPerSec = (long)adaptiveEngine.SmoothedSpeedBytesPerSec,
                HealthSummary = healthMonitor.CurrentSummary.IsAllHealthy
                    ? "healthy"
                    : healthMonitor.CurrentSummary.CriticalCount > 0
                        ? "critical"
                        : "warning",
                IconStyle = SettingsService.CurrentSettings.AppIcon.ToString().ToLowerInvariant()
            };
        }

        // ── Private ─────────────────────────────────────────────────

        private static string GenerateFingerprint(string url)
        {
            // Normalize URL for deduplication (ignore query params that may differ)
            var uri = Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed : null;
            if (uri is null) return url;

            return $"{uri.Host}{uri.AbsolutePath}".ToLowerInvariant();
        }

        private void CleanupFingerprints(object? state)
        {
            if (_isDisposed) return;

            var cutoff = DateTime.UtcNow.AddSeconds(-30);
            foreach (var kvp in _recentUrlFingerprints)
            {
                if (kvp.Value < cutoff)
                    _recentUrlFingerprints.TryRemove(kvp.Key, out _);
            }
        }

        private void UpdateTelemetry(object? state)
        {
            if (_isDisposed) return;

            var results = _pingHistory.ToArray();
            if (results.Length == 0)
            {
                ConnectionQualityScore = 100;
                AverageLatencyMs = 0;
                return;
            }

            var successRate = results.Count(r => r.Success) / (double)results.Length;
            var avgLatency = results.Where(r => r.Success).Select(r => r.LatencyMs);
            AverageLatencyMs = avgLatency.Any() ? avgLatency.Average() : 0;

            // Score based on success rate and latency
            int score = (int)(successRate * 100);
            if (AverageLatencyMs > 500) score -= 20;
            else if (AverageLatencyMs > 200) score -= 10;

            ConnectionQualityScore = Math.Clamp(score, 0, 100);
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _cleanupTimer.Dispose();
            _telemetryTimer.Dispose();
        }
    }

    // ── Bridge Types ────────────────────────────────────────────────

    internal readonly record struct PingResult(DateTime Timestamp, bool Success, double LatencyMs);

    internal sealed class BridgeRequest
    {
        public BrowserDownloadRequest Request { get; init; } = null!;
        public BridgeRequestPriority Priority { get; init; }
        public DateTime QueuedAtUtc { get; init; }
    }

    public enum BridgeRequestPriority
    {
        Low,
        Normal,
        High,
        Critical
    }

    /// <summary>
    /// Telemetry data sent to the browser extension so it can make smart decisions.
    /// </summary>
    public sealed record BridgeTelemetry
    {
        public int SystemHealthScore { get; init; }
        public int NetworkQualityScore { get; init; }
        public int RecommendedPollIntervalMs { get; init; }
        public int ActiveDownloads { get; init; }
        public int MaxConcurrent { get; init; }
        public bool IsFreezeRisk { get; init; }
        public bool IsAcceptingDownloads { get; init; }
        public long SpeedBytesPerSec { get; init; }
        public string HealthSummary { get; init; } = "healthy";
        public string IconStyle { get; init; } = "aqua";
    }
}
