using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Represents a download request captured from a browser extension via native messaging.
    /// </summary>
    public class BrowserDownloadRequest
    {
        /// <summary>
        /// The URL to download.
        /// </summary>
        [JsonPropertyName("url")]
        public string Url { get; set; } = string.Empty;

        /// <summary>
        /// Suggested filename from the browser.
        /// </summary>
        [JsonPropertyName("filename")]
        public string? Filename { get; set; }

        /// <summary>
        /// MIME type of the content.
        /// </summary>
        [JsonPropertyName("mime")]
        public string? MimeType { get; set; }

        /// <summary>
        /// File size in bytes (if known).
        /// </summary>
        [JsonPropertyName("fileSize")]
        public long? FileSize { get; set; }

        /// <summary>
        /// The page URL where the download was initiated.
        /// </summary>
        [JsonPropertyName("referrer")]
        public string? Referrer { get; set; }

        /// <summary>
        /// User-Agent header from the browser.
        /// </summary>
        [JsonPropertyName("userAgent")]
        public string? UserAgent { get; set; }

        /// <summary>
        /// Cookies for the download URL domain.
        /// </summary>
        [JsonPropertyName("cookies")]
        public string? Cookies { get; set; }

        /// <summary>
        /// Additional HTTP headers to include in the download request.
        /// </summary>
        [JsonPropertyName("headers")]
        public Dictionary<string, string>? Headers { get; set; }

        /// <summary>
        /// The browser that sent the request (chrome, edge, firefox).
        /// </summary>
        [JsonPropertyName("browser")]
        public string? Browser { get; set; }

        /// <summary>
        /// Whether to start the download immediately.
        /// </summary>
        [JsonPropertyName("autoStart")]
        public bool AutoStart { get; set; } = true;

        /// <summary>
        /// The page URL where the video/download originated (for yt-dlp extraction).
        /// </summary>
        [JsonPropertyName("pageUrl")]
        public string? PageUrl { get; set; }

        /// <summary>
        /// Page or video title from the browser tab.
        /// </summary>
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        /// <summary>
        /// File category determined by the extension's classification engine
        /// (video, audio, archive, document, program, image, disk, general).
        /// </summary>
        [JsonPropertyName("fileCategory")]
        public string? FileCategory { get; set; }

        /// <summary>
        /// Whether the URL is a known video hosting page (YouTube, Vimeo, etc.).
        /// </summary>
        [JsonPropertyName("isVideoPage")]
        public bool IsVideoPage { get; set; }

        /// <summary>
        /// Whether the URL is a streaming manifest (HLS/DASH).
        /// </summary>
        [JsonPropertyName("isStreaming")]
        public bool IsStreaming { get; set; }
    }
}
