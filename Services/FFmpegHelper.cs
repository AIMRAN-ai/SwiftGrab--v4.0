using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Helper class for FFmpeg operations including muxing, conversion, and HLS download.
    /// </summary>
    public static class FFmpegHelper
    {
        private static string? _ffmpegPath;
        private static bool? _isAvailable;

        /// <summary>
        /// Gets or sets the path to FFmpeg executable.
        /// </summary>
        public static string FFmpegPath
        {
            get => _ffmpegPath ?? "ffmpeg";
            set
            {
                _ffmpegPath = value;
                _isAvailable = null; // Reset availability check
            }
        }

        /// <summary>
        /// Checks if FFmpeg is available on the system.
        /// </summary>
        public static bool IsAvailable
        {
            get
            {
                // Cache only a positive result. A negative must be re-evaluated on the next
                // access: ffmpeg is often downloaded lazily after the first check, and caching
                // "false" would strand merge/HLS on the fallback path for the whole session.
                if (_isAvailable == true) return true;

                _isAvailable = CheckFFmpegAvailable();
                return _isAvailable.Value;
            }
        }

        private static bool CheckFFmpegAvailable()
        {
            try
            {
                // Check custom path first
                if (!string.IsNullOrEmpty(_ffmpegPath) && File.Exists(_ffmpegPath))
                    return true;

                // Check common locations
                var locations = new[]
                {
                    // App-managed copy downloaded by ToolsManager — this is where the app puts
                    // ffmpeg.exe, so check it FIRST. Without this, IsAvailable stays false even
                    // after a successful download and audio/video merge silently falls back.
                    ToolsManager.FFmpegPath,
                    "ffmpeg",
                    "ffmpeg.exe",
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg", "ffmpeg.exe"),
                    @"C:\ffmpeg\bin\ffmpeg.exe",
                    @"C:\Program Files\ffmpeg\bin\ffmpeg.exe"
                };

                foreach (var location in locations)
                {
                    if (TryRunFFmpeg(location))
                    {
                        _ffmpegPath = location;
                        return true;
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryRunFFmpeg(string path)
        {
            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = path,
                        Arguments = "-version",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };

                process.Start();
                process.WaitForExit(3000);
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Gets FFmpeg version information.
        /// </summary>
        public static async Task<string?> GetVersionAsync()
        {
            if (!IsAvailable) return null;

            var result = await RunFFmpegAsync("-version", CancellationToken.None).ConfigureAwait(false);
            return result.Output?.Split('\n')[0];
        }

        /// <summary>
        /// Merges video and audio files into a single output file.
        /// </summary>
        /// <param name="videoPath">Path to video file.</param>
        /// <param name="audioPath">Path to audio file.</param>
        /// <param name="outputPath">Output file path.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        public static async Task MergeVideoAudioAsync(
            string videoPath, 
            string audioPath, 
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            if (!IsAvailable)
                throw new InvalidOperationException("FFmpeg is not available");

            // Use copy codec for fast muxing without re-encoding
            var args = $"-i \"{videoPath}\" -i \"{audioPath}\" -c copy -map 0:v:0 -map 1:a:0 -y \"{outputPath}\"";
            
            var result = await RunFFmpegAsync(args, cancellationToken).ConfigureAwait(false);
            
            if (result.ExitCode != 0)
            {
                throw new Exception($"FFmpeg merge failed: {result.Error}");
            }
        }

        /// <summary>
        /// Downloads an HLS stream to a file.
        /// </summary>
        public static async Task DownloadHlsAsync(
            string manifestUrl, 
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            if (!IsAvailable)
                throw new InvalidOperationException("FFmpeg is not available");

            // Download and convert HLS to MP4
            var args = $"-i \"{manifestUrl}\" -c copy -bsf:a aac_adtstoasc -y \"{outputPath}\"";
            
            var result = await RunFFmpegAsync(args, cancellationToken).ConfigureAwait(false);
            
            if (result.ExitCode != 0)
            {
                throw new Exception($"FFmpeg HLS download failed: {result.Error}");
            }
        }

        /// <summary>
        /// Converts a video file to a different format.
        /// </summary>
        public static async Task ConvertAsync(
            string inputPath, 
            string outputPath,
            string? videoCodec = null,
            string? audioCodec = null,
            int? videoBitrate = null,
            int? audioBitrate = null,
            CancellationToken cancellationToken = default)
        {
            if (!IsAvailable)
                throw new InvalidOperationException("FFmpeg is not available");

            var args = new StringBuilder();
            args.Append($"-i \"{inputPath}\" ");

            if (!string.IsNullOrEmpty(videoCodec))
                args.Append($"-c:v {videoCodec} ");
            else
                args.Append("-c:v copy ");

            if (!string.IsNullOrEmpty(audioCodec))
                args.Append($"-c:a {audioCodec} ");
            else
                args.Append("-c:a copy ");

            if (videoBitrate.HasValue)
                args.Append($"-b:v {videoBitrate}k ");

            if (audioBitrate.HasValue)
                args.Append($"-b:a {audioBitrate}k ");

            args.Append($"-y \"{outputPath}\"");

            var result = await RunFFmpegAsync(args.ToString(), cancellationToken).ConfigureAwait(false);
            
            if (result.ExitCode != 0)
            {
                throw new Exception($"FFmpeg conversion failed: {result.Error}");
            }
        }

        /// <summary>
        /// Extracts audio from a video file.
        /// </summary>
        public static async Task ExtractAudioAsync(
            string inputPath, 
            string outputPath,
            string audioCodec = "aac",
            int? bitrate = null,
            CancellationToken cancellationToken = default)
        {
            if (!IsAvailable)
                throw new InvalidOperationException("FFmpeg is not available");

            var args = $"-i \"{inputPath}\" -vn -c:a {audioCodec}";
            
            if (bitrate.HasValue)
                args += $" -b:a {bitrate}k";
            
            args += $" -y \"{outputPath}\"";

            var result = await RunFFmpegAsync(args, cancellationToken).ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                throw new Exception($"FFmpeg audio extraction failed: {result.Error}");
            }
        }

        /// <summary>
        /// Converts a video file using FFmpeg with optional codec and bitrate parameters.
        /// </summary>
        public static async Task ConvertVideoAsync(string inputPath, string outputPath, string? videoCodec = null, string? audioCodec = null, int? videoBitrate = null, int? audioBitrate = null, CancellationToken cancellationToken = default)
        {
            if (!IsAvailable)
                throw new Exception("FFmpeg is not available");

            var args = $"-i \"{inputPath}\"";

            if (!string.IsNullOrEmpty(videoCodec))
                args += $" -vcodec {videoCodec}";
            else
                args += " -vcodec copy";

            if (videoBitrate.HasValue)
                args += $" -b:v {videoBitrate}k";

            if (!string.IsNullOrEmpty(audioCodec))
                args += $" -acodec {audioCodec}";
            else
                args += " -acodec copy";

            if (audioBitrate.HasValue)
                args += $" -b:a {audioBitrate}k";

            args += $" -y \"{outputPath}\"";

            var result = await RunFFmpegAsync(args, cancellationToken).ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                throw new Exception($"FFmpeg conversion failed: {result.Error}");
            }
        }

        /// <summary>
        /// Gets media information using FFprobe.
        /// </summary>
        public static async Task<MediaInfo?> GetMediaInfoAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (!IsAvailable) return null;

            var ffprobePath = FFmpegPath.Replace("ffmpeg", "ffprobe");
            var args = $"-v quiet -print_format json -show_format -show_streams \"{filePath}\"";

            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = ffprobePath,
                        Arguments = args,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    }
                };

                process.Start();

                var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

                if (process.ExitCode != 0) return null;

                // Parse JSON output (simplified)
                var info = new MediaInfo();
                
                if (output.Contains("\"duration\""))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(output, @"""duration""\s*:\s*""?([\d.]+)""?");
                    if (match.Success && double.TryParse(match.Groups[1].Value, out var duration))
                        info.DurationSeconds = duration;
                }

                if (output.Contains("\"width\""))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(output, @"""width""\s*:\s*(\d+)");
                    if (match.Success && int.TryParse(match.Groups[1].Value, out var width))
                        info.Width = width;
                }

                if (output.Contains("\"height\""))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(output, @"""height""\s*:\s*(\d+)");
                    if (match.Success && int.TryParse(match.Groups[1].Value, out var height))
                        info.Height = height;
                }

                return info;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Runs FFmpeg with the specified arguments.
        /// </summary>
        private static async Task<FFmpegResult> RunFFmpegAsync(string arguments, CancellationToken cancellationToken)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = FFmpegPath,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            var outputBuilder = new StringBuilder();
            var errorBuilder = new StringBuilder();

            process.OutputDataReceived += (s, e) =>
            {
                if (e.Data != null) outputBuilder.AppendLine(e.Data);
            };

            process.ErrorDataReceived += (s, e) =>
            {
                if (e.Data != null) errorBuilder.AppendLine(e.Data);
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            // Handle cancellation
            var registration = cancellationToken.Register(() =>
            {
                try { process.Kill(); } catch { }
            });

            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                registration.Dispose();
            }

            return new FFmpegResult
            {
                ExitCode = process.ExitCode,
                Output = outputBuilder.ToString(),
                Error = errorBuilder.ToString()
            };
        }

        /// <summary>
        /// Result of an FFmpeg operation.
        /// </summary>
        private class FFmpegResult
        {
            public int ExitCode { get; init; }
            public string? Output { get; init; }
            public string? Error { get; init; }
        }
    }

    /// <summary>
    /// Basic media information from FFprobe.
    /// </summary>
    public class MediaInfo
    {
        public double DurationSeconds { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public string? VideoCodec { get; set; }
        public string? AudioCodec { get; set; }
        public long? Bitrate { get; set; }
    }

    /// <summary>
    /// Wrapper implementation of IFFmpegService that delegates to the static FFmpegHelper class.
    /// Enables dependency injection of FFmpeg operations.
    /// </summary>
    public class FFmpegService : IFFmpegService
    {
        public bool IsAvailable => FFmpegHelper.IsAvailable;

        public async Task<string?> GetVersionAsync() => await FFmpegHelper.GetVersionAsync();

        public async Task ExecuteAsync(string arguments, CancellationToken cancellationToken = default)
        {
            if (!IsAvailable)
                throw new InvalidOperationException("FFmpeg is not available");

            var result = await RunFFmpegAsync(arguments, cancellationToken);
            if (result.ExitCode != 0)
                throw new Exception($"FFmpeg execution failed with exit code {result.ExitCode}: {result.Error}");
        }

        public async Task MergeVideoAudioAsync(string videoPath, string audioPath, string outputPath, CancellationToken cancellationToken = default)
            => await FFmpegHelper.MergeVideoAudioAsync(videoPath, audioPath, outputPath, cancellationToken);

        public async Task DownloadHlsAsync(string manifestUrl, string outputPath, CancellationToken cancellationToken = default)
            => await FFmpegHelper.DownloadHlsAsync(manifestUrl, outputPath, cancellationToken);

        public async Task ConvertVideoAsync(string inputPath, string outputPath, string? videoCodec = null, string? audioCodec = null, int? videoBitrate = null, int? audioBitrate = null, CancellationToken cancellationToken = default)
            => await FFmpegHelper.ConvertVideoAsync(inputPath, outputPath, videoCodec, audioCodec, videoBitrate, audioBitrate, cancellationToken);

        public async Task ExtractAudioAsync(string inputPath, string outputPath, string audioCodec = "aac", int? bitrate = null, CancellationToken cancellationToken = default)
            => await FFmpegHelper.ExtractAudioAsync(inputPath, outputPath, audioCodec, bitrate, cancellationToken);

        private async Task<FFmpegResult> RunFFmpegAsync(string arguments, CancellationToken cancellationToken)
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = FFmpegHelper.FFmpegPath,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            var outputBuilder = new StringBuilder();
            var errorBuilder = new StringBuilder();

            process.OutputDataReceived += (s, e) =>
            {
                if (e.Data != null) outputBuilder.AppendLine(e.Data);
            };

            process.ErrorDataReceived += (s, e) =>
            {
                if (e.Data != null) errorBuilder.AppendLine(e.Data);
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var registration = cancellationToken.Register(() =>
            {
                try { process.Kill(); } catch { }
            });

            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            finally
            {
                registration.Dispose();
            }

            return new FFmpegResult
            {
                ExitCode = process.ExitCode,
                Output = outputBuilder.ToString(),
                Error = errorBuilder.ToString()
            };
        }

        private class FFmpegResult
        {
            public int ExitCode { get; init; }
            public string? Output { get; init; }
            public string? Error { get; init; }
        }
    }
}

