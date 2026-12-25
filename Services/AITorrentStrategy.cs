using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// AI-powered torrent download strategy engine.
    /// Makes intelligent decisions about peer management, bandwidth allocation,
    /// piece selection, and health monitoring for torrent downloads.
    /// 
    /// Key responsibilities:
    /// • Smart bandwidth allocation between active torrents
    /// • Peer quality scoring and connection management
    /// • Intelligent piece selection strategy (sequential for video, rarest-first for others)
    /// • Torrent health assessment (seed/peer ratio, tracker status)
    /// • Auto-throttle upload to maintain download speed
    /// • Stall detection with tracker re-announce
    /// • Smart seeding decisions based on ratio and system load
    /// </summary>
    public sealed class AITorrentStrategy
    {
        private static readonly Lazy<AITorrentStrategy> _instance = new(() => new AITorrentStrategy());
        public static AITorrentStrategy Instance => _instance.Value;

        /// <summary>Raised when the AI makes a torrent strategic decision.</summary>
        public event EventHandler<TorrentStrategyDecision>? DecisionMade;

        // ── Bandwidth Allocation ────────────────────────────────────

        /// <summary>
        /// Calculates optimal bandwidth allocation across multiple active torrents.
        /// Torrents with more seeds get proportionally more bandwidth; stalled torrents get priority boost.
        /// </summary>
        public TorrentBandwidthPlan AllocateBandwidth(
            IEnumerable<TorrentDownloadItem> activeTorrents,
            long totalAvailableBandwidthBps)
        {
            var torrents = activeTorrents.Where(t => t.IsActive).ToList();
            var plan = new TorrentBandwidthPlan();

            if (torrents.Count == 0 || totalAvailableBandwidthBps <= 0)
                return plan;

            var aiEngine = SwiftGrabAIEngine.Instance;

            // Under system pressure: limit total torrent bandwidth to 50%
            if (aiEngine.SystemHealthScore < 40)
            {
                totalAvailableBandwidthBps /= 2;
                plan.IsThrottled = true;
                plan.ThrottleReason = "System under pressure — torrent bandwidth halved";
            }

            // Score each torrent by health and priority
            var scored = torrents.Select(t => new
            {
                Torrent = t,
                Score = CalculateTorrentScore(t)
            }).OrderByDescending(x => x.Score).ToList();

            double totalScore = scored.Sum(x => x.Score);
            if (totalScore <= 0) totalScore = scored.Count;

            foreach (var entry in scored)
            {
                var share = totalScore > 0
                    ? (long)(totalAvailableBandwidthBps * (entry.Score / totalScore))
                    : totalAvailableBandwidthBps / scored.Count;

                // Minimum 50 KB/s per torrent
                share = Math.Max(share, 50 * 1024);

                plan.Allocations[entry.Torrent.InfoHash] = new BandwidthAllocation
                {
                    MaxDownloadBps = share,
                    MaxUploadBps = Math.Min(share / 3, 512 * 1024), // Upload capped at 1/3 of download
                    Priority = entry.Score > 1.5 ? TorrentAIPriority.High :
                               entry.Score > 0.5 ? TorrentAIPriority.Normal : TorrentAIPriority.Low
                };
            }

            return plan;
        }

        // ── Health Assessment ────────────────────────────────────────

        /// <summary>
        /// Evaluates the health of a torrent based on multiple signals.
        /// Returns a comprehensive health report with recommendations.
        /// </summary>
        public TorrentHealthReport AssessHealth(TorrentDownloadItem torrent)
        {
            ArgumentNullException.ThrowIfNull(torrent);

            var report = new TorrentHealthReport
            {
                InfoHash = torrent.InfoHash,
                OverallHealth = TorrentHealth.Healthy
            };

            // Seed ratio assessment
            if (torrent.Seeds == 0 && torrent.Peers == 0)
            {
                report.OverallHealth = TorrentHealth.Critical;
                report.Issues.Add("No seeds or peers available");
                report.Recommendations.Add(TorrentRecoveryAction.ForceReannounce);
                report.Recommendations.Add(TorrentRecoveryAction.AddPublicTrackers);
            }
            else if (torrent.Seeds == 0)
            {
                report.OverallHealth = TorrentHealth.Warning;
                report.Issues.Add($"No seeds, {torrent.Peers} peer(s) only — download may stall");
                report.Recommendations.Add(TorrentRecoveryAction.ForceReannounce);
            }
            else if (torrent.ConnectedSeeds < 2 && torrent.TotalBytes > 100 * 1024 * 1024)
            {
                report.OverallHealth = TorrentHealth.Warning;
                report.Issues.Add($"Only {torrent.ConnectedSeeds} connected seed(s) for large file");
            }

            // Speed assessment
            if (torrent.Status == TorrentDownloadStatus.Downloading && torrent.DownloadSpeed < 1024)
            {
                if (torrent.Progress > 0 && torrent.Progress < 99)
                {
                    report.OverallHealth = report.OverallHealth == TorrentHealth.Critical
                        ? TorrentHealth.Critical
                        : TorrentHealth.Warning;
                    report.Issues.Add("Download speed critically low (< 1 KB/s)");
                    report.Recommendations.Add(TorrentRecoveryAction.IncreasePeerConnections);
                }
            }

            // Ratio assessment (for seeding decisions)
            if (torrent.Ratio >= 2.0)
            {
                report.SeedingSuggestion = "Ratio target reached — safe to stop seeding";
            }
            else if (torrent.Ratio >= 1.0)
            {
                report.SeedingSuggestion = "Good citizen ratio — continue seeding if possible";
            }

            // ETA assessment
            if (torrent.Status == TorrentDownloadStatus.Downloading && torrent.Eta.TotalHours > 24)
            {
                report.Issues.Add($"Estimated {torrent.Eta.TotalHours:F0}h remaining — consider adding trackers");
                report.Recommendations.Add(TorrentRecoveryAction.AddPublicTrackers);
            }

            ReportDecision("health_assessment",
                $"{torrent.Name}: {report.OverallHealth} — {report.Issues.Count} issue(s)");

            return report;
        }

        // ── Piece Selection Strategy ────────────────────────────────

        /// <summary>
        /// Determines the optimal piece selection strategy for a torrent.
        /// Video files benefit from sequential download; other files use rarest-first.
        /// </summary>
        public PieceSelectionStrategy RecommendPieceStrategy(TorrentDownloadItem torrent)
        {
            ArgumentNullException.ThrowIfNull(torrent);

            // If user explicitly set sequential, respect it
            if (torrent.IsSequential)
                return PieceSelectionStrategy.Sequential;

            // Detect if this is a video torrent
            bool isVideo = torrent.Files?.Any(f =>
                IsVideoFile(f.Path)) ?? false;

            bool isSingleLargeVideo = torrent.Files?.Count == 1 &&
                                      (torrent.Files.First().Size > 100 * 1024 * 1024) &&
                                      isVideo;

            // Single large video → sequential for streaming capability
            if (isSingleLargeVideo)
            {
                ReportDecision("piece_strategy", $"Sequential for video: {torrent.Name}");
                return PieceSelectionStrategy.Sequential;
            }

            // Multi-file with video → prioritize video files
            if (isVideo && (torrent.Files?.Count ?? 0) > 1)
            {
                ReportDecision("piece_strategy", $"Video priority for multi-file: {torrent.Name}");
                return PieceSelectionStrategy.VideoPriority;
            }

            // Default: rarest-first for optimal swarm health
            return PieceSelectionStrategy.RarestFirst;
        }

        // ── Smart Seeding Decisions ─────────────────────────────────

        /// <summary>
        /// Determines if a completed torrent should continue seeding.
        /// Considers ratio, system load, and network conditions.
        /// </summary>
        public SeedingDecision ShouldContinueSeeding(TorrentDownloadItem torrent)
        {
            ArgumentNullException.ThrowIfNull(torrent);

            var aiEngine = SwiftGrabAIEngine.Instance;

            // Always stop seeding if system is critically loaded
            if (aiEngine.SystemHealthScore < 20)
            {
                return new SeedingDecision
                {
                    ShouldSeed = false,
                    Reason = "System critically loaded — pausing seed to free resources",
                    MaxUploadBps = 0
                };
            }

            // Check ratio target
            var settings = SettingsService.CurrentSettings;
            if (torrent.Ratio >= 2.0)
            {
                return new SeedingDecision
                {
                    ShouldSeed = false,
                    Reason = $"Ratio target reached ({torrent.Ratio:F1})",
                    MaxUploadBps = 0
                };
            }

            // Under moderate load: seed at reduced speed
            if (aiEngine.SystemHealthScore < 50)
            {
                return new SeedingDecision
                {
                    ShouldSeed = true,
                    Reason = "System under load — seeding at reduced rate",
                    MaxUploadBps = 128 * 1024 // 128 KB/s cap
                };
            }

            // Normal: seed freely
            return new SeedingDecision
            {
                ShouldSeed = true,
                Reason = $"Seeding normally (ratio: {torrent.Ratio:F2})",
                MaxUploadBps = 0 // 0 = settings-configured limit
            };
        }

        // ── Connection Management ───────────────────────────────────

        /// <summary>
        /// Recommends optimal connection limits based on current conditions.
        /// </summary>
        public TorrentConnectionRecommendation GetConnectionRecommendation(int activeTorrentCount)
        {
            var aiEngine = SwiftGrabAIEngine.Instance;
            var settings = SettingsService.CurrentSettings;
            var maxConnections = settings.MaxTorrentConnections;

            // Under system pressure: reduce connections
            if (aiEngine.SystemHealthScore < 30)
            {
                return new TorrentConnectionRecommendation
                {
                    MaxTotalConnections = Math.Max(20, maxConnections / 4),
                    MaxPerTorrent = Math.Max(5, 20),
                    MaxHalfOpen = 4,
                    Reason = "System under pressure — reduced connections"
                };
            }

            if (aiEngine.SystemHealthScore < 60)
            {
                return new TorrentConnectionRecommendation
                {
                    MaxTotalConnections = Math.Max(50, maxConnections / 2),
                    MaxPerTorrent = Math.Max(10, 30),
                    MaxHalfOpen = 6,
                    Reason = "Moderate system load — connections reduced"
                };
            }

            // Normal: use configured settings
            return new TorrentConnectionRecommendation
            {
                MaxTotalConnections = maxConnections,
                MaxPerTorrent = Math.Min(50, maxConnections / Math.Max(1, activeTorrentCount)),
                MaxHalfOpen = 8,
                Reason = "Normal operation"
            };
        }

        // ── Stall Recovery ──────────────────────────────────────────

        /// <summary>
        /// Analyzes a stalled torrent and recommends recovery actions.
        /// </summary>
        public TorrentRecoveryPlan AnalyzeStall(TorrentDownloadItem torrent)
        {
            ArgumentNullException.ThrowIfNull(torrent);

            var plan = new TorrentRecoveryPlan { InfoHash = torrent.InfoHash };

            // No peers at all → critical, need tracker help
            if (torrent.Seeds == 0 && torrent.Peers == 0)
            {
                plan.Actions.Add(TorrentRecoveryAction.ForceReannounce);
                plan.Actions.Add(TorrentRecoveryAction.AddPublicTrackers);
                plan.Actions.Add(TorrentRecoveryAction.EnableDHT);
                plan.Severity = TorrentStallSeverity.Critical;
                plan.Reason = "No peers found — adding trackers and re-announcing";
                return plan;
            }

            // Has peers but no download → connection issues
            if (torrent.ConnectedSeeds == 0 && torrent.Seeds > 0)
            {
                plan.Actions.Add(TorrentRecoveryAction.ForceReannounce);
                plan.Actions.Add(TorrentRecoveryAction.IncreasePeerConnections);
                plan.Severity = TorrentStallSeverity.Warning;
                plan.Reason = $"{torrent.Seeds} seeds available but none connected";
                return plan;
            }

            // Connected but slow → bandwidth issue
            if (torrent.DownloadSpeed < 1024 && torrent.ConnectedSeeds > 0)
            {
                plan.Actions.Add(TorrentRecoveryAction.IncreasePeerConnections);
                plan.Severity = TorrentStallSeverity.Warning;
                plan.Reason = "Connected to seeds but download speed very low";
                return plan;
            }

            plan.Severity = TorrentStallSeverity.Info;
            plan.Reason = "No clear stall detected";
            return plan;
        }

        // ── Helpers ─────────────────────────────────────────────────

        private static double CalculateTorrentScore(TorrentDownloadItem torrent)
        {
            double score = 1.0;

            // More seeds = higher score (better chance of good speed)
            if (torrent.ConnectedSeeds > 10) score += 0.5;
            else if (torrent.ConnectedSeeds > 5) score += 0.3;
            else if (torrent.ConnectedSeeds == 0) score -= 0.5;

            // Nearly complete torrents get priority (finish them off)
            if (torrent.Progress > 90) score += 0.5;
            else if (torrent.Progress > 50) score += 0.2;

            // Stalled torrents get a small boost to try to get them moving
            if (torrent.DownloadSpeed < 1024 && torrent.Progress > 0) score += 0.3;

            return Math.Max(0.1, score);
        }

        private static bool IsVideoFile(string path)
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext is ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv"
                or ".webm" or ".m4v" or ".mpg" or ".mpeg" or ".ts";
        }

        private void ReportDecision(string type, string reason)
        {
            DecisionMade?.Invoke(this, new TorrentStrategyDecision
            {
                DecisionType = type,
                Reason = reason,
                TimestampUtc = DateTime.UtcNow
            });
            Debug.WriteLine($"[AITorrentStrategy] {type}: {reason}");
        }
    }

    // ── Torrent AI Types ────────────────────────────────────────────

    public sealed record TorrentStrategyDecision
    {
        public string DecisionType { get; init; } = "";
        public string Reason { get; init; } = "";
        public DateTime TimestampUtc { get; init; }
    }

    public sealed class TorrentBandwidthPlan
    {
        public Dictionary<string, BandwidthAllocation> Allocations { get; } = new();
        public bool IsThrottled { get; set; }
        public string? ThrottleReason { get; set; }
    }

    public sealed class BandwidthAllocation
    {
        public long MaxDownloadBps { get; set; }
        public long MaxUploadBps { get; set; }
        public TorrentAIPriority Priority { get; set; }
    }

    public enum TorrentAIPriority
    {
        Low,
        Normal,
        High
    }

    public sealed class TorrentHealthReport
    {
        public string InfoHash { get; set; } = "";
        public TorrentHealth OverallHealth { get; set; }
        public List<string> Issues { get; } = new();
        public List<TorrentRecoveryAction> Recommendations { get; } = new();
        public string? SeedingSuggestion { get; set; }
    }

    public enum TorrentHealth
    {
        Healthy,
        Warning,
        Critical
    }

    public enum TorrentRecoveryAction
    {
        ForceReannounce,
        AddPublicTrackers,
        EnableDHT,
        IncreasePeerConnections,
        ReducePeerConnections,
        SwitchToSequential,
        PauseAndRetry
    }

    public enum PieceSelectionStrategy
    {
        RarestFirst,
        Sequential,
        VideoPriority
    }

    public sealed class SeedingDecision
    {
        public bool ShouldSeed { get; init; }
        public string Reason { get; init; } = "";
        public long MaxUploadBps { get; init; }
    }

    public sealed class TorrentConnectionRecommendation
    {
        public int MaxTotalConnections { get; init; }
        public int MaxPerTorrent { get; init; }
        public int MaxHalfOpen { get; init; }
        public string Reason { get; init; } = "";
    }

    public sealed class TorrentRecoveryPlan
    {
        public string InfoHash { get; set; } = "";
        public TorrentStallSeverity Severity { get; set; }
        public string Reason { get; set; } = "";
        public List<TorrentRecoveryAction> Actions { get; } = new();
    }

    public enum TorrentStallSeverity
    {
        Info,
        Warning,
        Critical
    }
}
