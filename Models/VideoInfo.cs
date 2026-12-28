using System;
using System.Collections.Generic;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Contains complete information about a video from any source.
    /// </summary>
    public class VideoInfo
    {
        /// <summary>
        /// Unique identifier for the video (platform-specific).
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// Video title.
        /// </summary>
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// Video description.
        /// </summary>
        public string? Description { get; set; }

        /// <summary>
        /// Original page URL where video was found.
        /// </summary>
        public string PageUrl { get; set; } = string.Empty;

        /// <summary>
        /// Duration in seconds.
        /// </summary>
        public double DurationSeconds { get; set; }

        /// <summary>
        /// Formatted duration string (HH:MM:SS).
        /// </summary>
        public string Duration => TimeSpan.FromSeconds(DurationSeconds).ToString(@"hh\:mm\:ss");

        /// <summary>
        /// Thumbnail URL.
        /// </summary>
        public string? ThumbnailUrl { get; set; }

        /// <summary>
        /// Channel or uploader name.
        /// </summary>
        public string? Author { get; set; }

        /// <summary>
        /// Upload date.
        /// </summary>
        public DateTime? UploadDate { get; set; }

        /// <summary>
        /// View count (if available).
        /// </summary>
        public long? ViewCount { get; set; }

        /// <summary>
        /// Source platform (youtube, vimeo, twitter, generic, etc.).
        /// </summary>
        public string Platform { get; set; } = "generic";

        /// <summary>
        /// All available video formats/qualities.
        /// </summary>
        public List<VideoFormat> Formats { get; set; } = new();

        /// <summary>
        /// Audio-only formats (for separate audio download or muxing).
        /// </summary>
        public List<VideoFormat> AudioFormats { get; set; } = new();

        /// <summary>
        /// Video-only formats (require audio muxing).
        /// </summary>
        public List<VideoFormat> VideoOnlyFormats { get; set; } = new();

        /// <summary>
        /// Combined video+audio formats (no muxing needed).
        /// </summary>
        public List<VideoFormat> CombinedFormats { get; set; } = new();

        /// <summary>
        /// HLS/M3U8 master playlist URL (if available).
        /// </summary>
        public string? HlsManifestUrl { get; set; }

        /// <summary>
        /// DASH/MPD manifest URL (if available).
        /// </summary>
        public string? DashManifestUrl { get; set; }

        /// <summary>
        /// Whether video is live stream.
        /// </summary>
        public bool IsLive { get; set; }

        /// <summary>
        /// Whether video requires age verification.
        /// </summary>
        public bool IsAgeRestricted { get; set; }

        /// <summary>
        /// True when the page HTML was read directly because yt-dlp could not. Format IDs then mean nothing to yt-dlp.
        /// </summary>
        public bool IsNativeResult { get; set; }

        /// <summary>
        /// Error message if extraction failed.
        /// </summary>
        public string? ErrorMessage { get; set; }

        /// <summary>
        /// Whether extraction was successful.
        /// </summary>
        public bool IsValid => string.IsNullOrEmpty(ErrorMessage) && Formats.Count > 0;

        /// <summary>
        /// Gets the best quality combined format.
        /// </summary>
        public VideoFormat? GetBestCombinedFormat()
        {
            return CombinedFormats
                .OrderByDescending(f => f.Height ?? 0)
                .ThenByDescending(f => f.Bitrate ?? 0)
                .FirstOrDefault();
        }

        /// <summary>
        /// Gets the best quality video-only format.
        /// </summary>
        public VideoFormat? GetBestVideoFormat()
        {
            return VideoOnlyFormats
                .OrderByDescending(f => f.Height ?? 0)
                .ThenByDescending(f => f.Bitrate ?? 0)
                .FirstOrDefault();
        }

        /// <summary>
        /// Gets the best audio format. AAC comes first: Windows players show a picture
        /// without sound when an MP4 file carries Opus.
        /// </summary>
        public VideoFormat? GetBestAudioFormat()
        {
            return AudioFormats
                .OrderByDescending(f => f.Extension == "m4a" || f.AudioCodec?.StartsWith("mp4a", StringComparison.Ordinal) == true)
                .ThenByDescending(f => f.AudioBitrate ?? f.Bitrate ?? 0)
                .FirstOrDefault();
        }

        /// <summary>
        /// Gets formats filtered by resolution.
        /// </summary>
        public IEnumerable<VideoFormat> GetFormatsByResolution(int height)
        {
            return Formats.Where(f => f.Height == height);
        }
    }
}
