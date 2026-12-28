using SwiftGrab.Models;
using SwiftGrab.Services.VideoExtractors;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services;

/// <summary>
/// Coordinates video extraction and downloading with format selection and merging.
/// Uses yt-dlp as primary backend with fallback to native extraction.
/// Provides comprehensive error diagnostics and progress reporting.
/// </summary>
public class VideoDownloadService
{
    private readonly HttpClient _httpClient;
    private readonly List<VideoExtractorBase> _extractors;
    private readonly SegmentedDownloadService _downloadService;
    private readonly YtDlpService _ytDlpService;

    /// <summary>
    /// Event raised when extraction progress updates.
    /// </summary>
    public event EventHandler<string>? StatusChanged;

    /// <summary>
    /// Event raised when download progress updates.
    /// </summary>
    public event EventHandler<VideoDownloadProgress>? ProgressChanged;

    public VideoDownloadService(YtDlpService ytDlpService)
    {
        ArgumentNullException.ThrowIfNull(ytDlpService);
        _ytDlpService = ytDlpService;

        // Use shared HttpClient to avoid socket exhaustion
        _httpClient = Helpers.HttpHelper.SharedClient;

        _downloadService = new SegmentedDownloadService();

        // Register extractors (order matters - specific extractors first)
        _extractors =
        [
            new GenericVideoExtractor()
        ];
    }

    /// <summary>
    /// Extracts video information from a URL.
    /// Uses yt-dlp as primary method with fallback to native extractors.
    /// </summary>
    public async Task<VideoInfo> ExtractAsync(string url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        StatusChanged?.Invoke(this, "Analyzing URL...");

        void OnYtDlpStatus(object? s, string msg) => StatusChanged?.Invoke(this, msg);

        string? failure = null;

        // Try yt-dlp first (most reliable for YouTube and other platforms)
        try
        {
            StatusChanged?.Invoke(this, "Using yt-dlp for extraction...");
            _ytDlpService.StatusChanged += OnYtDlpStatus;
            try
            {
                var ytDlpInfo = await _ytDlpService.ExtractInfoAsync(url, cancellationToken);

                if (ytDlpInfo.IsValid)
                {
                    StatusChanged?.Invoke(this, $"Found {ytDlpInfo.Formats.Count} formats via yt-dlp");
                    return ytDlpInfo;
                }
                // Reading the page HTML helps small sites. Large platforms would only yield previews or adverts.
                if (Views.AddUrlDialog.IsVideoLink(url)) return ytDlpInfo;
                failure = ytDlpInfo.ErrorMessage;
            }
            finally
            {
                _ytDlpService.StatusChanged -= OnYtDlpStatus;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        // Fallback to native extractors
        var extractor = _extractors.FirstOrDefault(e => e.CanExtract(url));
        if (extractor is null)
        {
            var errorMsg = "No extractor found for this URL";
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportWarning("VideoDownloadService", errorMsg);
            return new VideoInfo
            {
                PageUrl = url,
                ErrorMessage = errorMsg
            };
        }

        StatusChanged?.Invoke(this, $"Using {extractor.Name} extractor...");

        try
        {
            var info = await extractor.ExtractAsync(url, cancellationToken).ConfigureAwait(false);

            info.IsNativeResult = true;
            if (!info.IsValid) info.ErrorMessage = failure ?? info.ErrorMessage;

            if (info.IsValid)
            {
                StatusChanged?.Invoke(this, $"Found {info.Formats.Count} formats");
            }
            else
            {
                StatusChanged?.Invoke(this, $"Extraction failed: {info.ErrorMessage}");
            }

            return info;
        }
        catch (Exception ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException($"VideoDownloadService: Native extraction failed for {url}", ex);
            throw;
        }
    }

        /// <summary>
        /// Downloads a video with the specified format.
        /// For YouTube and other yt-dlp-supported sites, routes through yt-dlp for
        /// the complete download pipeline to avoid expired CDN token issues.
        /// 
        /// Includes professional-grade validation:
        /// - Pre-download path validation
        /// - Disk space checking
        /// - Tool availability verification
        /// - Comprehensive error diagnostics
        /// </summary>
        public async Task<VideoDownloadResult> DownloadAsync(
            VideoInfo videoInfo,
            VideoFormat format,
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(videoInfo);
            ArgumentNullException.ThrowIfNull(format);
            ArgumentNullException.ThrowIfNull(outputPath);

            var result = new VideoDownloadResult
            {
                VideoInfo = videoInfo,
                Format = format,
                OutputPath = outputPath
            };

            try
            {
                // Pre-download validation
                var validationError = ValidateDownloadRequest(outputPath);
                if (validationError is not null)
                {
                    result.Success = false;
                    result.ErrorMessage = validationError;
                    StatusChanged?.Invoke(this, validationError);
                    return result;
                }

                StatusChanged?.Invoke(this, $"Downloading {format.QualityLabel}...");

                // Ensure output directory exists
                var directory = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    try
                    {
                        Directory.CreateDirectory(directory);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        result.ErrorMessage = $"Access denied creating output directory: {ex.Message}";
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Access denied creating directory", ex);
                        StatusChanged?.Invoke(this, result.ErrorMessage);
                        return result;
                    }
                    catch (IOException ex)
                    {
                        result.ErrorMessage = $"I/O error creating output directory: {ex.Message}";
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: I/O error creating directory", ex);
                        StatusChanged?.Invoke(this, result.ErrorMessage);
                        return result;
                    }
                }

                // Route through yt-dlp when available — it handles 1000+ sites including
                // YouTube (with fresh CDN tokens at download time), Twitch, Vimeo, Bilibili,
                // and many more. yt-dlp gracefully reports unsupported URLs.
                if (_ytDlpService.IsAvailable)
                {
                    try
                    {
                        await _ytDlpService.EnsureToolsAsync(cancellationToken).ConfigureAwait(false);

                        void OnProgress(object? s, VideoDownloadProgress p) => ProgressChanged?.Invoke(this, p);
                        void OnStatus(object? s, string msg) => StatusChanged?.Invoke(this, msg);

                        _ytDlpService.ProgressChanged += OnProgress;
                        _ytDlpService.StatusChanged += OnStatus;
                        try
                        {
                            // Video-only formats (every YouTube DASH stream above 720p) carry no
                            // audio track. Passing the raw format id straight to yt-dlp downloads a
                            // silent file. When FFmpeg is present, request the chosen video PLUS the
                            // best audio and let yt-dlp mux them ("id+bestaudio"), falling back to the
                            // bare video-only id if muxing is impossible. Without FFmpeg we cannot mux,
                            // so drop to the best combined stream (<= the chosen height) that already
                            // contains audio — trading resolution for a file that actually has sound.
                            string? ytFormatId = format.FormatId;
                            if (format.IsVideoOnly && !string.IsNullOrEmpty(format.FormatId))
                            {
                                if (_ytDlpService.IsFFmpegAvailable)
                                {
                                    ytFormatId = $"{format.FormatId}+bestaudio/{format.FormatId}";
                                }
                                else if (format.Height.HasValue)
                                {
                                    ytFormatId = $"best[height<={format.Height}]/best";
                                }
                                else
                                {
                                    ytFormatId = "best";
                                }
                            }

                            var ytResult = await _ytDlpService.DownloadAsync(
                                videoInfo.PageUrl,
                                outputPath,
                                formatId: ytFormatId,
                                maxHeight: format.Height,
                                audioOnly: format.IsAudioOnly,
                                cancellationToken: cancellationToken).ConfigureAwait(false);

                            result.Success = ytResult.Success;
                            result.OutputPath = ytResult.OutputPath;
                            result.ErrorMessage = ytResult.ErrorMessage;
                            result.AudioMerged = ytResult.AudioMerged;
                            return result;
                        }
                        finally
                        {
                            _ytDlpService.ProgressChanged -= OnProgress;
                            _ytDlpService.StatusChanged -= OnStatus;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        result.Success = false;
                        result.ErrorMessage = "Download cancelled";
                        throw;
                    }
                    catch (Exception ex)
                    {
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: yt-dlp download failed", ex);
                        result.Success = false;
                        result.ErrorMessage = $"yt-dlp download failed: {ex.Message}";
                        StatusChanged?.Invoke(this, result.ErrorMessage);
                    }
                }

                // Direct streaming path for non-yt-dlp sites or when yt-dlp unavailable.
                // Use a fresh CancellationTokenSource linked to the original to avoid
                // the original token being cancelled/exhausted by yt-dlp's attempt.
                using var fallbackCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var fallbackToken = fallbackCts.Token;

                if (format.IsCombined || format.Container == "hls")
                {
                    await DownloadSingleStreamAsync(format, outputPath, fallbackToken).ConfigureAwait(false);
                    result.Success = true;
                }
                else if (format.IsVideoOnly)
                {
                    var audioFormat = videoInfo.GetBestAudioFormat();
                    if (audioFormat is null)
                    {
                        await DownloadSingleStreamAsync(format, outputPath, fallbackToken).ConfigureAwait(false);
                        result.Success = true;
                        result.AudioMerged = false;
                    }
                    else
                    {
                        result = await DownloadAndMergeAsync(format, audioFormat, outputPath, fallbackToken).ConfigureAwait(false);
                    }
                }
                else if (format.IsAudioOnly)
                {
                    await DownloadSingleStreamAsync(format, outputPath, fallbackToken).ConfigureAwait(false);
                    result.Success = true;
                }

                if (result.Success)
                    StatusChanged?.Invoke(this, "Download completed!");
            }
            catch (OperationCanceledException)
            {
                result.Success = false;
                result.ErrorMessage = "Download cancelled";
                StatusChanged?.Invoke(this, "Download cancelled");
            }
            catch (HttpRequestException ex)
            {
                result.Success = false;
                result.ErrorMessage = $"Network error: {ex.Message}";
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Network error during download", ex);
                StatusChanged?.Invoke(this, $"Download failed: {ex.Message}");
            }
            catch (IOException ex)
            {
                result.Success = false;
                result.ErrorMessage = $"I/O error: {ex.Message}";
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: I/O error during download", ex);
                StatusChanged?.Invoke(this, $"Download failed: {ex.Message}");
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = $"Unexpected error: {ex.Message}";
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Unexpected error during download", ex);
                StatusChanged?.Invoke(this, $"Download failed: {ex.Message}");
            }

            return result;
        }

        /// <summary>
        /// Validates download request before attempting download.
        /// Returns error message if validation fails; null if OK.
        /// </summary>
        private string? ValidateDownloadRequest(string outputPath)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
                return "Output path is required";

            try
            {
                var directory = Path.GetDirectoryName(outputPath) ?? Environment.CurrentDirectory;

                // Check disk space (require at least 500MB free)
                var driveInfo = new DriveInfo(Path.GetPathRoot(directory) ?? "C:\\");
                if (driveInfo.AvailableFreeSpace < 500L * 1024L * 1024L)
                    return "Insufficient disk space (minimum 500MB required)";

                // Verify directory path is valid
                if (Path.GetInvalidPathChars().Any(c => directory.Contains(c)))
                    return "Invalid output directory path";
            }
            catch (ArgumentException ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Invalid output path", ex);
                return $"Invalid output path: {ex.Message}";
            }
            catch (Exception ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Error validating download request", ex);
                return $"Error validating path: {ex.Message}";
            }

            return null;
        }

        /// <summary>
        /// Downloads a single stream (video or audio).
        /// </summary>
        private async Task DownloadSingleStreamAsync(VideoFormat format, string outputPath, CancellationToken cancellationToken)
        {
            if (format.Container == "hls" || format.Url.Contains(".m3u8"))
            {
                await DownloadHlsStreamAsync(format.Url, outputPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await DownloadDirectStreamAsync(format.Url, outputPath, format.HttpHeaders, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Downloads a direct stream with progress tracking.
        /// </summary>
        private async Task DownloadDirectStreamAsync(
            string url, 
            string outputPath, 
            Dictionary<string, string>? headers,
            CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            
            // Add custom headers
            if (headers != null)
            {
                foreach (var header in headers)
                {
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? 0;
            var downloadedBytes = 0L;

            await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var fileStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            var buffer = new byte[81920];
            int bytesRead;
            var lastReportTime = DateTime.UtcNow;

            while ((bytesRead = await contentStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                downloadedBytes += bytesRead;

                // Report progress every 100ms
                if ((DateTime.UtcNow - lastReportTime).TotalMilliseconds > 100)
                {
                    var progress = totalBytes > 0 ? (double)downloadedBytes / totalBytes * 100 : 0;
                    ProgressChanged?.Invoke(this, new VideoDownloadProgress
                    {
                        DownloadedBytes = downloadedBytes,
                        TotalBytes = totalBytes,
                        ProgressPercent = progress,
                        Stage = "Downloading"
                    });
                    lastReportTime = DateTime.UtcNow;
                }
            }

            ProgressChanged?.Invoke(this, new VideoDownloadProgress
            {
                DownloadedBytes = downloadedBytes,
                TotalBytes = totalBytes,
                ProgressPercent = 100,
                Stage = "Completed"
            });
        }

        /// <summary>
        /// Downloads an HLS stream using FFmpeg or segment downloading.
        /// </summary>
        private async Task DownloadHlsStreamAsync(string manifestUrl, string outputPath, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(manifestUrl);
            ArgumentNullException.ThrowIfNull(outputPath);

            StatusChanged?.Invoke(this, "Downloading HLS stream...");

            // Try using FFmpeg if available
            if (FFmpegHelper.IsAvailable)
            {
                try
                {
                    await FFmpegHelper.DownloadHlsAsync(manifestUrl, outputPath, cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: FFmpeg HLS download failed, falling back to segment download", ex);
                    StatusChanged?.Invoke(this, "FFmpeg method failed, using segment download...");
                }
            }

            // Fallback: Download segments manually
            try
            {
                var manifest = await _httpClient.GetStringAsync(manifestUrl, cancellationToken).ConfigureAwait(false);
                var baseUrl = manifestUrl.Substring(0, manifestUrl.LastIndexOf('/') + 1);

                // Parse segment URLs
                var segmentUrls = new List<string>();
                foreach (var line in manifest.Split('\n'))
                {
                    var trimmedLine = line.Trim();
                    if (!trimmedLine.StartsWith("#") && !string.IsNullOrEmpty(trimmedLine))
                    {
                        var segmentUrl = trimmedLine.StartsWith("http") ? trimmedLine : baseUrl + trimmedLine;
                        segmentUrls.Add(segmentUrl);
                    }
                }

                // Download all segments
                var tempDir = Path.Combine(Path.GetTempPath(), $"swiftgrab_hls_{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDir);

                try
                {
                    var segmentFiles = new List<string>();
                    for (int i = 0; i < segmentUrls.Count; i++)
                    {
                        var segmentPath = Path.Combine(tempDir, $"segment_{i:D5}.ts");
                        await DownloadDirectStreamAsync(segmentUrls[i], segmentPath, null, cancellationToken).ConfigureAwait(false);
                        segmentFiles.Add(segmentPath);

                        var progress = (double)(i + 1) / segmentUrls.Count * 100;
                        ProgressChanged?.Invoke(this, new VideoDownloadProgress
                        {
                            ProgressPercent = progress,
                            Stage = $"Downloading segment {i + 1}/{segmentUrls.Count}"
                        });
                    }

                    // Concatenate segments
                    StatusChanged?.Invoke(this, "Merging segments...");
                    await ConcatenateSegmentsAsync(segmentFiles, outputPath, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    // Cleanup temp directory
                    try 
                    { 
                        Directory.Delete(tempDir, true); 
                    }
                    catch (Exception ex)
                    {
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportWarning("VideoDownloadService", $"Failed to cleanup temp directory: {ex.Message}");
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Failed to download HLS manifest", ex);
                throw;
            }
            catch (IOException ex)
            {
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: I/O error during HLS download", ex);
                throw;
            }
        }

        /// <summary>
        /// Concatenates TS segments into a single file.
        /// </summary>
        private async Task ConcatenateSegmentsAsync(List<string> segmentPaths, string outputPath, CancellationToken cancellationToken)
        {
            await using var outputStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            
            foreach (var segmentPath in segmentPaths)
            {
                await using var segmentStream = new FileStream(segmentPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
                await segmentStream.CopyToAsync(outputStream, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Downloads video and audio separately, then merges them.
        /// </summary>
        private async Task<VideoDownloadResult> DownloadAndMergeAsync(
            VideoFormat videoFormat,
            VideoFormat audioFormat,
            string outputPath,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(videoFormat);
            ArgumentNullException.ThrowIfNull(audioFormat);
            ArgumentNullException.ThrowIfNull(outputPath);

            var result = new VideoDownloadResult
            {
                Format = videoFormat,
                OutputPath = outputPath
            };

            var tempDir = Path.Combine(Path.GetTempPath(), $"swiftgrab_merge_{Guid.NewGuid():N}");

            try
            {
                Directory.CreateDirectory(tempDir);
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = $"Failed to create temp directory: {ex.Message}";
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Failed to create merge temp directory", ex);
                return result;
            }

            var videoPath = Path.Combine(tempDir, $"video.{videoFormat.Extension}");
            var audioPath = Path.Combine(tempDir, $"audio.{audioFormat.Extension}");

            try
            {
                // Download video
                StatusChanged?.Invoke(this, $"Downloading video ({videoFormat.QualityLabel})...");
                await DownloadSingleStreamAsync(videoFormat, videoPath, cancellationToken).ConfigureAwait(false);

                // Download audio
                StatusChanged?.Invoke(this, $"Downloading audio ({audioFormat.QualityLabel})...");
                await DownloadSingleStreamAsync(audioFormat, audioPath, cancellationToken).ConfigureAwait(false);

                // Merge using FFmpeg
                if (!FFmpegHelper.IsAvailable)
                {
                    result.Success = false;
                    result.ErrorMessage = "FFmpeg is required to merge video and audio. Please install FFmpeg.";

                    try
                    {
                        // Copy video file as output (without audio)
                        File.Copy(videoPath, outputPath, true);
                        result.AudioMerged = false;
                    }
                    catch (Exception ex)
                    {
                        result.ErrorMessage = $"Failed to save video without audio: {ex.Message}";
                        (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Failed to copy video fallback", ex);
                    }

                    return result;
                }

                StatusChanged?.Invoke(this, "Merging video and audio...");
                await FFmpegHelper.MergeVideoAudioAsync(videoPath, audioPath, outputPath, cancellationToken).ConfigureAwait(false);

                result.Success = true;
                result.AudioMerged = true;
            }
            catch (OperationCanceledException)
            {
                result.Success = false;
                result.ErrorMessage = "Download cancelled";
                throw;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
                (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("VideoDownloadService: Error during download and merge", ex);
            }
            finally
            {
                // Cleanup temp files
                try 
                { 
                    Directory.Delete(tempDir, true); 
                }
                catch (Exception ex)
                {
                    (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportWarning("VideoDownloadService", $"Failed to cleanup merge temp directory: {ex.Message}");
                }
            }

            return result;
        }

        /// <summary>
        /// Gets all available resolutions for a video.
        /// </summary>
        public static IEnumerable<VideoResolution> GetAvailableResolutions(VideoInfo info)
        {
            ArgumentNullException.ThrowIfNull(info);
            return info.Formats
                .Where(f => f.Height.HasValue)
                .Select(f => f.Resolution)
                .Distinct()
                .OrderByDescending(r => (int)r);
        }

        /// <summary>
        /// Gets the best format for a specific resolution.
        /// </summary>
        public static VideoFormat? GetBestFormatForResolution(VideoInfo info, VideoResolution resolution)
        {
            ArgumentNullException.ThrowIfNull(info);
            var height = (int)resolution;

            // Try combined formats first
            var combined = info.CombinedFormats
                .Where(f => f.Height == height)
                .OrderByDescending(f => f.Bitrate ?? 0)
                .FirstOrDefault();

            if (combined is not null) 
                return combined;

            // Try video-only formats
            return info.VideoOnlyFormats
                .Where(f => f.Height == height)
                .OrderByDescending(f => f.Bitrate ?? 0)
                .FirstOrDefault();
        }
    }

    /// <summary>
    /// Progress information for video downloads.
    /// </summary>
    public class VideoDownloadProgress
    {
        public long DownloadedBytes { get; set; }
        public long TotalBytes { get; set; }
        public double ProgressPercent { get; set; }
        public double Percentage { get => ProgressPercent; set => ProgressPercent = value; }
        public string Stage { get; set; } = string.Empty;
        public double SpeedBytesPerSec { get; set; }
        public string TotalSizeText { get; set; } = "";
        public string SpeedText { get; set; } = "";
        public string EtaText { get; set; } = "";
    }

    /// <summary>
    /// Result of a video download operation with comprehensive diagnostics.
    /// </summary>
    public class VideoDownloadResult
    {
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }

        /// <summary>Something the user should know about a successful download, such as a missing audio track.</summary>
        public string? Note { get; set; }
        public VideoInfo? VideoInfo { get; set; }
        public VideoFormat? Format { get; set; }
        public string OutputPath { get; set; } = string.Empty;
        public bool AudioMerged { get; set; }
        public long FileSizeBytes { get; set; }

        /// <summary>
        /// Number of retry attempts performed during download (0 = first attempt succeeded).
        /// </summary>
        public int RetryAttempts { get; set; }

        /// <summary>
        /// Exit code returned by yt-dlp or external tool (if applicable).
        /// 0 = success, non-zero = failure. Useful for distinguishing failure types.
        /// </summary>
        public int? ToolExitCode { get; set; }

        /// <summary>
        /// Reason code for failure if the tool exited with non-zero code.
        /// Examples: "network_error", "format_not_found", "playlist_restriction", "timeout", "merge_failed"
        /// </summary>
        public string? FailureReason { get; set; }

        /// <summary>
        /// Total elapsed time for the download operation in milliseconds.
        /// Useful for identifying whether timeouts are configured appropriately.
        /// </summary>
        public long ElapsedMilliseconds { get; set; }

        /// <summary>
        /// Name or path of the actual output file that was downloaded.
        /// May differ from requested OutputPath if yt-dlp selected a different extension.
        /// </summary>
        public string? ActualOutputFile { get; set; }

        /// <summary>
        /// Version of yt-dlp used for the download (if available).
        /// Helps correlate failures to specific tool versions.
        /// </summary>
        public string? ToolVersion { get; set; }

        /// <summary>
        /// True if the download completed but the output file failed verification.
        /// Indicates possible corruption or incomplete write.
        /// </summary>
        public bool OutputValidationFailed { get; set; }

        /// <summary>
        /// Detailed error information from yt-dlp stderr for advanced diagnostics.
        /// Only populated if EnableVideoDownloadDiagnostics is enabled in settings.
        /// </summary>
        public string? DetailedErrorInfo { get; set; }
    }
