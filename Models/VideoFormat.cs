using System;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Represents a specific video format/quality option.
    /// </summary>
    public class VideoFormat
    {
        /// <summary>
        /// Format identifier (platform-specific).
        /// </summary>
        public string FormatId { get; set; } = string.Empty;

        /// <summary>
        /// Direct download URL for this format.
        /// </summary>
        public string Url { get; set; } = string.Empty;

        /// <summary>
        /// File extension (mp4, webm, m4a, etc.).
        /// </summary>
        public string Extension { get; set; } = "mp4";

        /// <summary>
        /// Container format (mp4, webm, mkv, etc.).
        /// </summary>
        public string? Container { get; set; }

        /// <summary>
        /// Video codec (h264, vp9, av1, etc.).
        /// </summary>
        public string? VideoCodec { get; set; }

        /// <summary>
        /// Audio codec (aac, opus, mp3, etc.).
        /// </summary>
        public string? AudioCodec { get; set; }

        /// <summary>
        /// Video width in pixels.
        /// </summary>
        public int? Width { get; set; }

        /// <summary>
        /// Video height in pixels (resolution).
        /// </summary>
        public int? Height { get; set; }

        /// <summary>
        /// Frame rate (fps).
        /// </summary>
        public double? Fps { get; set; }

        /// <summary>
        /// Total bitrate in bits per second.
        /// </summary>
        public long? Bitrate { get; set; }

        /// <summary>
        /// Video bitrate in bits per second.
        /// </summary>
        public long? VideoBitrate { get; set; }

        /// <summary>
        /// Audio bitrate in bits per second.
        /// </summary>
        public long? AudioBitrate { get; set; }

        /// <summary>
        /// Audio sample rate in Hz.
        /// </summary>
        public int? AudioSampleRate { get; set; }

        /// <summary>
        /// Number of audio channels.
        /// </summary>
        public int? AudioChannels { get; set; }

        /// <summary>
        /// File size in bytes (if known).
        /// </summary>
        public long? FileSize { get; set; }

        /// <summary>
        /// Whether this format contains video.
        /// </summary>
        public bool HasVideo => !string.IsNullOrEmpty(VideoCodec) && VideoCodec != "none";

        /// <summary>
        /// Whether this format contains audio.
        /// </summary>
        public bool HasAudio => !string.IsNullOrEmpty(AudioCodec) && AudioCodec != "none";

        /// <summary>
        /// Whether this is a video-only format (requires audio muxing).
        /// </summary>
        public bool IsVideoOnly => HasVideo && !HasAudio;

        /// <summary>
        /// Whether this is an audio-only format.
        /// </summary>
        public bool IsAudioOnly => HasAudio && !HasVideo;

        /// <summary>
        /// Whether this is a combined video+audio format.
        /// </summary>
        public bool IsCombined => HasVideo && HasAudio;

        /// <summary>
        /// Quality label (1080p, 720p, etc.).
        /// </summary>
        public string QualityLabel
        {
            get
            {
                if (Height.HasValue)
                {
                    var fps = Fps.HasValue && Fps.Value > 30 ? $"{(int)Fps.Value}" : "";
                    return $"{Height}p{fps}";
                }
                if (IsAudioOnly && AudioBitrate.HasValue)
                {
                    return $"{AudioBitrate.Value / 1000}kbps";
                }
                return "Unknown";
            }
        }

        /// <summary>
        /// Resolution category for sorting.
        /// </summary>
        public VideoResolution Resolution
        {
            get
            {
                return Height switch
                {
                    >= 2160 => VideoResolution.UHD4K,
                    >= 1440 => VideoResolution.QHD1440p,
                    >= 1080 => VideoResolution.FullHD1080p,
                    >= 720 => VideoResolution.HD720p,
                    >= 480 => VideoResolution.SD480p,
                    >= 360 => VideoResolution.SD360p,
                    >= 240 => VideoResolution.SD240p,
                    >= 144 => VideoResolution.SD144p,
                    _ => VideoResolution.Unknown
                };
            }
        }

        /// <summary>
        /// Human-readable format description.
        /// </summary>
        public string Description
        {
            get
            {
                var parts = new List<string>();

                if (HasVideo)
                {
                    parts.Add(QualityLabel);
                    if (!string.IsNullOrEmpty(VideoCodec))
                        parts.Add(VideoCodec.ToUpperInvariant());
                }

                if (HasAudio && !string.IsNullOrEmpty(AudioCodec))
                {
                    parts.Add(AudioCodec.ToUpperInvariant());
                }

                if (!string.IsNullOrEmpty(Extension))
                {
                    parts.Add($".{Extension}");
                }

                if (FileSize.HasValue)
                {
                    parts.Add(FormatFileSize(FileSize.Value));
                }

                return string.Join(" | ", parts);
            }
        }

        /// <summary>
        /// Format bytes to human-readable size.
        /// </summary>
        private static string FormatFileSize(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            double size = bytes;
            int order = 0;
            while (size >= 1024 && order < sizes.Length - 1)
            {
                order++;
                size /= 1024;
            }
            return $"{size:0.##} {sizes[order]}";
        }

        /// <summary>
        /// URL expiration time (if applicable).
        /// </summary>
        public DateTime? ExpiresAt { get; set; }

        /// <summary>
        /// Whether the URL has expired.
        /// </summary>
        public bool IsExpired => ExpiresAt.HasValue && DateTime.UtcNow > ExpiresAt.Value;

        /// <summary>
        /// Additional HTTP headers required for download.
        /// </summary>
        public Dictionary<string, string>? HttpHeaders { get; set; }

        /// <summary>
        /// Whether format requires decryption.
        /// </summary>
        public bool RequiresDecryption { get; set; }

        /// <summary>
        /// HLS/DASH segment count (for streaming formats).
        /// </summary>
        public int? SegmentCount { get; set; }

        /// <summary>
        /// Notes or additional info about this format.
        /// </summary>
        public string? Note { get; set; }
    }

    /// <summary>
    /// Video resolution categories.
    /// </summary>
    public enum VideoResolution
    {
        Unknown = 0,
        SD144p = 144,
        SD240p = 240,
        SD360p = 360,
        SD480p = 480,
        HD720p = 720,
        FullHD1080p = 1080,
        QHD1440p = 1440,
        UHD4K = 2160,
        UHD8K = 4320
    }
}
