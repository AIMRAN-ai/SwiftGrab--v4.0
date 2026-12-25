using System;
using System.IO;

namespace SwiftGrab.Models
{
    /// <summary>
    /// Application settings model for persisting user preferences.
    /// </summary>
    public class AppSettings
    {
        // General Settings
        public string DefaultDownloadFolder { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        public bool StartWithWindows { get; set; } = false;
        public bool MinimizeToTray { get; set; } = true;
        public bool ShowNotifications { get; set; } = true;
        public bool ConfirmBeforeDelete { get; set; } = true;
        public bool ConfirmBeforeExit { get; set; } = false;

        // Appearance Settings
        public ThemeMode Theme { get; set; } = ThemeMode.Dark;
        public AccentColor AccentColor { get; set; } = AccentColor.Teal;
        public AppIconStyle AppIcon { get; set; } = AppIconStyle.Aqua;
        public string? CustomLogoPath { get; set; } = null;
        public bool ShowToolbarLabels { get; set; } = true;
        public bool CompactMode { get; set; } = false;
        public bool EnableAcrylic { get; set; } = true;
        public ThemeRenderStyle ThemeStyle { get; set; } = ThemeRenderStyle.Acrylic;
        public MahAppsColorTheme MahAppsTheme { get; set; } = MahAppsColorTheme.Blue;
        public bool PreserveAnimationsInAcrylic { get; set; } = true;

        // Download Settings
        public int MaxSimultaneousDownloads { get; set; } = 3;
        public int SegmentsPerDownload { get; set; } = 8;
        public int MaxDownloadSpeedKBps { get; set; } = 0; // 0 = unlimited
        public int MaxUploadSpeedKBps { get; set; } = 0;   // 0 = unlimited
        public bool AutoStartDownloads { get; set; } = true;
        public bool ResumeUnfinishedOnStartup { get; set; } = true;

        // Torrent Settings
        public int TorrentListenPort { get; set; } = 6881;
        public bool EnableDht { get; set; } = true;
        public bool EnableUpnp { get; set; } = true;
        public bool EnableNatPmp { get; set; } = true;
        public int MaxTorrentConnections { get; set; } = 200;

        // Browser Integration
        public bool EnableBrowserIntegration { get; set; } = true;
        public bool CaptureFromChrome { get; set; } = true;
        public bool CaptureFromEdge { get; set; } = true;
        public bool CaptureFromFirefox { get; set; } = false;
        public string[] FileExtensionsToCapture { get; set; } = new[]
        {
            ".zip", ".rar", ".7z", ".exe", ".msi", ".iso",
            ".mp4", ".mkv", ".avi", ".mov", ".wmv",
            ".mp3", ".flac", ".wav", ".aac",
            ".pdf", ".doc", ".docx", ".xls", ".xlsx"
        };
        public int MinFileSizeToCaptureMB { get; set; } = 1;

        // Scheduler Settings
        public bool EnableScheduler { get; set; } = false;
        public TimeSpan ScheduleStartTime { get; set; } = new TimeSpan(22, 0, 0); // 10 PM
        public TimeSpan ScheduleEndTime { get; set; } = new TimeSpan(6, 0, 0);    // 6 AM

        // Advanced Settings
        public int ConnectionTimeout { get; set; } = 30;
        public int RetryAttempts { get; set; } = 3;
        public int RetryDelaySeconds { get; set; } = 5;
        public string UserAgent { get; set; } = "SwiftGrab/4.0";
        public bool UseSystemProxy { get; set; } = true;
        public string? ProxyAddress { get; set; }
        public int ProxyPort { get; set; } = 8080;

        // Stream Capture Settings (Browser Extension HLS/DASH Downloads)
        public int StreamCaptureMaxConcurrentSegments { get; set; } = 8;
        public int StreamCaptureSegmentTimeoutSeconds { get; set; } = 30;

        // ---------------------------------------------------------------------
        // yt-dlp authentication and transport settings
        // ---------------------------------------------------------------------

        /// <summary>
        /// Browser to read cookies from via yt-dlp's --cookies-from-browser, or null for none.
        /// Required for the "tv" Innertube client (which otherwise returns only DRM-protected
        /// formats) and for age-restricted or members-only videos.
        /// </summary>
        public string? CookieBrowser { get; set; }

        /// <summary>
        /// Optional browser profile passed to --cookies-from-browser as "browser:profile".
        /// Leave null to use the most recently accessed profile.
        /// </summary>
        public string? CookieProfile { get; set; }

        /// <summary>
        /// Disables TLS certificate validation for yt-dlp invocations (--no-check-certificates).
        /// </summary>
        /// <remarks>
        /// Default FALSE, deliberately. This was previously hardcoded on for every run,
        /// which made tool downloads and media fetches interceptable. Users behind a
        /// TLS-inspecting corporate proxy can enable it explicitly as an escape hatch.
        /// </remarks>
        public bool AllowInsecureCertificates { get; set; } = false;

        // Video Download Reliability Settings (for yt-dlp and related tools)
        /// <summary>
        /// Maximum time (in seconds) allowed for a single video download before timeout.
        /// Default: 1800 seconds (30 minutes). Increase for large files or slow connections.
        /// </summary>
        public int VideoDownloadTimeoutSeconds { get; set; } = 1800;

        /// <summary>
        /// Maximum number of retry attempts for failed video downloads (transient errors).
        /// Default: 3. Applies exponential backoff between retries.
        /// </summary>
        public int VideoDownloadMaxRetries { get; set; } = 3;

        /// <summary>
        /// Base delay (in seconds) for exponential backoff retry strategy.
        /// Actual delay = base * (2 ^ attemptNumber), capped at ToolDownloadMaxBackoffSeconds.
        /// Default: 2 seconds.
        /// </summary>
        public int VideoDownloadRetryBackoffSeconds { get; set; } = 2;

        /// <summary>
        /// Maximum backoff delay (in seconds) between video download retries.
        /// Prevents excessive wait times after many failures.
        /// Default: 30 seconds.
        /// </summary>
        public int VideoDownloadMaxBackoffSeconds { get; set; } = 30;

        /// <summary>
        /// Maximum age (in days) for yt-dlp binary before automatic update is triggered.
        /// YouTube API changes frequently; shorter intervals ensure compatibility.
        /// Default: 1 day. Set to 0 to disable auto-updates.
        /// </summary>
        public int ToolUpdateIntervalDays { get; set; } = 1;

        /// <summary>
        /// Timeout (in seconds) for downloading and extracting video tools (yt-dlp, FFmpeg).
        /// Default: 300 seconds (5 minutes).
        /// </summary>
        public int ToolDownloadTimeoutSeconds { get; set; } = 300;

        /// <summary>
        /// Enable detailed diagnostics for video download failures.
        /// When enabled, provides detailed error info for debugging.
        /// Default: true in Debug builds, false in Release.
        /// </summary>
        public bool EnableVideoDownloadDiagnostics { get; set; } = 
#if DEBUG
            true;
#else
            false;
#endif

        /// <summary>
        /// Applies safe bounds and default fallbacks to loaded settings.
        /// </summary>
        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(DefaultDownloadFolder))
            {
                DefaultDownloadFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }

            MaxSimultaneousDownloads = Math.Clamp(MaxSimultaneousDownloads, 1, 10);
            SegmentsPerDownload = Math.Clamp(SegmentsPerDownload, 1, 32);
            MinFileSizeToCaptureMB = Math.Clamp(MinFileSizeToCaptureMB, 0, 10240);
            ConnectionTimeout = Math.Clamp(ConnectionTimeout, 5, 300);
            RetryAttempts = Math.Clamp(RetryAttempts, 0, 10);
            RetryDelaySeconds = Math.Clamp(RetryDelaySeconds, 1, 120);
            TorrentListenPort = Math.Clamp(TorrentListenPort, 1024, 65535);
            MaxTorrentConnections = Math.Clamp(MaxTorrentConnections, 10, 1000);
            ProxyPort = Math.Clamp(ProxyPort, 1, 65535);
            StreamCaptureMaxConcurrentSegments = Math.Clamp(StreamCaptureMaxConcurrentSegments, 1, 32);
            StreamCaptureSegmentTimeoutSeconds = Math.Clamp(StreamCaptureSegmentTimeoutSeconds, 5, 300);

            // Normalize video download reliability settings
            VideoDownloadTimeoutSeconds = Math.Clamp(VideoDownloadTimeoutSeconds, 60, 14400);    // 1 min to 4 hours
            VideoDownloadMaxRetries = Math.Clamp(VideoDownloadMaxRetries, 0, 10);
            VideoDownloadRetryBackoffSeconds = Math.Clamp(VideoDownloadRetryBackoffSeconds, 1, 60);
            VideoDownloadMaxBackoffSeconds = Math.Clamp(VideoDownloadMaxBackoffSeconds, 5, 300);
            ToolUpdateIntervalDays = Math.Clamp(ToolUpdateIntervalDays, 0, 30);                  // 0 = disabled, max 30 days
            ToolDownloadTimeoutSeconds = Math.Clamp(ToolDownloadTimeoutSeconds, 60, 1800);       // 1 min to 30 min
        }
    }

    public enum ThemeMode
    {
        Light,
        Dark,
        System
    }

    public enum AccentColor
    {
        Teal,
        Blue,
        Purple,
        Orange,
        Red,
        Green,
        Pink,
        Amber
    }

    public enum ThemeRenderStyle
    {
        MahApps,
        Acrylic
    }

    public enum MahAppsColorTheme
    {
        Blue,
        Teal,
        Green,
        Purple,
        Orange,
        Red
    }

    /// <summary>
    /// Available app icon styles. Each maps to an ICO and PNG in Assets/Icons/.
    /// </summary>
    public enum AppIconStyle
    {
        Aqua,
        Sunset,
        Cosmic,
        Classic
    }
}
