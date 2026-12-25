using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SwiftGrab.Models;

namespace SwiftGrab.Services
{
    /// <summary>
    /// AI-powered video download strategy engine.
    /// Makes intelligent decisions about video format selection, quality levels, retry strategies,
    /// and download method (yt-dlp vs direct) based on real-time system and network conditions.
    /// </summary>
    public sealed class AIVideoDownloadStrategy
    {
        private static readonly Lazy<AIVideoDownloadStrategy> _instance = new(() => new AIVideoDownloadStrategy());
        public static AIVideoDownloadStrategy Instance => _instance.Value;

        /// <summary>
        /// Raised when the AI makes a strategic decision about a video download.
        /// </summary>
        public event EventHandler<VideoStrategyDecision>? DecisionMade;

        /// <summary>
        /// Selects the best format from available formats based on current conditions.
        /// Considers network speed, system load, disk space, and user preferences.
        /// </summary>
        public VideoFormat? SelectOptimalFormat(
            VideoInfo videoInfo,
            string? preferredQuality = null,
            bool audioOnly = false)
        {
            if (videoInfo?.Formats is null || videoInfo.Formats.Count == 0)
                return null;

            var aiEngine = SwiftGrabAIEngine.Instance;
            var maxHeight = aiEngine.GetRecommendedMaxVideoHeight();
            var settings = SettingsService.CurrentSettings;

            // User preference overrides AI when system is healthy
            if (!string.IsNullOrEmpty(preferredQuality) && aiEngine.SystemHealthScore > 50)
            {
                var preferred = ParseQualityToHeight(preferredQuality);
                if (preferred > 0) maxHeight = preferred;
            }

            // Audio-only request
            if (audioOnly)
            {
                var bestAudio = videoInfo.AudioFormats
                    .OrderByDescending(f => f.AudioBitrate ?? 0)
                    .FirstOrDefault();

                if (bestAudio is not null)
                {
                    ReportDecision("audio_selected", $"Selected audio: {bestAudio.AudioBitrate ?? 0} bps");
                    return bestAudio;
                }
            }

            // Prefer combined formats (video+audio) to avoid FFmpeg merge dependency
            var candidates = videoInfo.CombinedFormats
                .Where(f => (f.Height ?? 0) <= maxHeight && (f.Height ?? 0) > 0)
                .OrderByDescending(f => f.Height ?? 0)
                .ThenByDescending(f => f.Bitrate ?? 0)
                .ToList();

            if (candidates.Count > 0)
            {
                var best = candidates.First();
                ReportDecision("combined_format", $"Selected {best.QualityLabel} combined ({best.Height}p)");
                return best;
            }

            // Fall back to video-only + audio merge if FFmpeg is available
            var ytDlpService = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<YtDlpService>(App.Services);
            if (ytDlpService.IsFFmpegAvailable)
            {
                var videoOnly = videoInfo.VideoOnlyFormats
                    .Where(f => (f.Height ?? 0) <= maxHeight && (f.Height ?? 0) > 0)
                    .OrderByDescending(f => f.Height ?? 0)
                    .ThenByDescending(f => f.Bitrate ?? 0)
                    .FirstOrDefault();

                if (videoOnly is not null)
                {
                    ReportDecision("merge_format", $"Selected {videoOnly.QualityLabel} video-only + audio merge");
                    return videoOnly;
                }
            }

            // Last resort: any available format
            var fallback = videoInfo.Formats
                .OrderByDescending(f => f.Height ?? 0)
                .ThenByDescending(f => f.Bitrate ?? 0)
                .FirstOrDefault();

            if (fallback is not null)
            {
                ReportDecision("fallback_format", $"Fallback: {fallback.QualityLabel}");
            }

            return fallback;
        }

        /// <summary>
        /// Builds the optimal yt-dlp format selector string based on conditions.
        /// </summary>
        public string BuildSmartFormatSelector(
            string? formatId = null,
            int? maxHeight = null,
            bool audioOnly = false)
        {
            var aiEngine = SwiftGrabAIEngine.Instance;

            if (!string.IsNullOrEmpty(formatId))
                return formatId;

            if (audioOnly)
                return "bestaudio[ext=m4a]/bestaudio";

            // Use AI-recommended max height if not specified
            var effectiveMaxHeight = maxHeight ?? aiEngine.GetRecommendedMaxVideoHeight();

            // Under system pressure: prefer combined formats to skip FFmpeg merge
            if (aiEngine.SystemHealthScore < 50)
            {
                return $"best[height<={effectiveMaxHeight}]/" +
                       $"bestvideo[height<={effectiveMaxHeight}]+bestaudio";
            }

            // Normal: prefer best quality with merge capability
            return $"bestvideo[height<={effectiveMaxHeight}]+bestaudio/" +
                   $"best[height<={effectiveMaxHeight}]";
        }

        /// <summary>
        /// Determines the optimal yt-dlp player client chain for a given URL.
        /// YouTube changes its API frequently; this method selects the best strategy.
        /// </summary>
        public IReadOnlyList<string> GetPlayerClientChain(string url)
        {
            if (IsYouTubeUrl(url))
            {
                // Primary: ios + web_creator bypasses bot-checks without cookies
                // Fallback 1: android_vr has different DRM handling
                // Fallback 2: tv_embedded for age-restricted content
                return new[] { "ios,web_creator", "android_vr", "tv_embedded" };
            }

            // Non-YouTube: no special client needed
            return new[] { "" };
        }

        /// <summary>
        /// Determines if a stalled video download should be retried with a lower quality.
        /// </summary>
        public VideoRecoveryAction AnalyzeVideoStall(
            string downloadId,
            string url,
            int currentHeight,
            int failureCount)
        {
            var aiEngine = SwiftGrabAIEngine.Instance;

            // If system is critically unhealthy, pause everything
            if (aiEngine.SystemHealthScore < 15)
            {
                return new VideoRecoveryAction
                {
                    Action = VideoRecoveryType.PauseAndWait,
                    Reason = "System critically loaded — pausing video download",
                    WaitMs = 10000
                };
            }

            // After 2+ failures: try lower quality
            if (failureCount >= 2 && currentHeight > 360)
            {
                var lowerHeight = currentHeight switch
                {
                    >= 2160 => 1080,
                    >= 1440 => 1080,
                    >= 1080 => 720,
                    >= 720 => 480,
                    _ => 360
                };

                return new VideoRecoveryAction
                {
                    Action = VideoRecoveryType.DowngradeQuality,
                    Reason = $"Downgrading from {currentHeight}p to {lowerHeight}p after {failureCount} failures",
                    NewMaxHeight = lowerHeight
                };
            }

            // After 1 failure: retry with different client
            if (failureCount >= 1 && IsYouTubeUrl(url))
            {
                return new VideoRecoveryAction
                {
                    Action = VideoRecoveryType.RetryWithAlternateClient,
                    Reason = "Retrying with alternate YouTube client"
                };
            }

            // Default: retry with backoff
            return new VideoRecoveryAction
            {
                Action = VideoRecoveryType.RetryWithBackoff,
                Reason = "Retrying with exponential backoff",
                WaitMs = Math.Min(1000 * (int)Math.Pow(2, failureCount), 30000)
            };
        }

        /// <summary>
        /// Determines the best download method for a URL.
        /// </summary>
        public VideoDownloadMethod RecommendDownloadMethod(string url, string? mime = null)
        {
            // Known video platforms → always use yt-dlp
            if (IsVideoHostingUrl(url))
                return VideoDownloadMethod.YtDlp;

            // Streaming manifests → yt-dlp handles HLS/DASH natively
            var lowerUrl = url.ToLowerInvariant();
            if (lowerUrl.Contains(".m3u8") || lowerUrl.Contains(".mpd"))
                return VideoDownloadMethod.YtDlp;

            // Direct video file URLs → use segmented download for better speed
            if (IsDirectVideoFile(url))
                return VideoDownloadMethod.Segmented;

            // MIME type hints
            if (mime?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true)
                return VideoDownloadMethod.Segmented;

            // Unknown → try yt-dlp first (it handles most cases)
            return VideoDownloadMethod.YtDlp;
        }

        private static int ParseQualityToHeight(string quality)
        {
            return quality?.ToLowerInvariant() switch
            {
                "8k" => 4320,
                "4k" or "2160p" => 2160,
                "2k" or "1440p" => 1440,
                "1080p" or "fhd" => 1080,
                "720p" or "hd" => 720,
                "480p" or "sd" => 480,
                "360p" => 360,
                "240p" => 240,
                "best" => int.MaxValue,
                _ => 0
            };
        }

        private static bool IsYouTubeUrl(string url) =>
            url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
            url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase);

        private static bool IsVideoHostingUrl(string url)
        {
            var patterns = new[]
            {
                "youtube.com", "youtu.be", "vimeo.com", "dailymotion.com",
                "facebook.com/watch", "twitter.com", "x.com", "instagram.com",
                "tiktok.com", "twitch.tv", "streamable.com", "bilibili.com",
                "reddit.com"
            };
            return patterns.Any(p => url.Contains(p, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsDirectVideoFile(string url)
        {
            var path = url.Split('?')[0].Split('#')[0].ToLowerInvariant();
            var videoExts = new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v" };
            return videoExts.Any(e => path.EndsWith(e));
        }

        private void ReportDecision(string type, string reason)
        {
            DecisionMade?.Invoke(this, new VideoStrategyDecision
            {
                DecisionType = type,
                Reason = reason,
                TimestampUtc = DateTime.UtcNow
            });
            Debug.WriteLine($"[AIVideoStrategy] {type}: {reason}");
        }
    }

    // ── Video Strategy Types ────────────────────────────────────────

    public sealed record VideoStrategyDecision
    {
        public string DecisionType { get; init; } = "";
        public string Reason { get; init; } = "";
        public DateTime TimestampUtc { get; init; }
    }

    public sealed class VideoRecoveryAction
    {
        public VideoRecoveryType Action { get; init; }
        public string Reason { get; init; } = "";
        public int? NewMaxHeight { get; init; }
        public int WaitMs { get; init; }
    }

    public enum VideoRecoveryType
    {
        RetryWithBackoff,
        RetryWithAlternateClient,
        DowngradeQuality,
        PauseAndWait,
        Abort
    }

    public enum VideoDownloadMethod
    {
        YtDlp,
        Segmented,
        Direct
    }
}
