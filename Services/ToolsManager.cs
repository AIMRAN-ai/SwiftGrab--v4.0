using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Manages automatic download and installation of FFmpeg and yt-dlp tools.
    /// These tools are required for video merging and reliable video extraction.
    /// 
    /// Implements professional-grade reliability features:
    /// - Exponential backoff retry logic (transient HTTP errors, timeouts)
    /// - Timeout enforcement for all network operations
    /// - Automatic fallback URLs for critical tools
    /// - Temp file cleanup on failure
    /// - Comprehensive diagnostics and error reporting
    /// </summary>
    public class ToolsManager
    {
        private static readonly string ToolsPath = Path.Combine(App.AppDataDirectory, "tools");

        /// <summary>Tools shipped beside SwiftGrab.exe by the installer and the portable package.</summary>
        private static readonly string BundledPath = Path.Combine(AppContext.BaseDirectory, "tools");

        private static string LocalYtDlpPath => Path.Combine(ToolsPath, "yt-dlp.exe");

        // Tool paths
        public static string YtDlpPath => Locate("yt-dlp.exe");
        public static string FFmpegPath => Locate("ffmpeg.exe");
        public static string FFprobePath => Locate("ffprobe.exe");
        public static string Aria2Path => Locate("aria2c.exe");
        public static string DenoPath => Locate("deno.exe");

        private static string Locate(string name) => Locate(ToolsPath, BundledPath, name);

        /// <summary>A copy the user downloaded or repaired wins over the bundled one.</summary>
        internal static string Locate(string local, string bundled, string name)
        {
            var installed = Path.Combine(local, name);
            var shipped = Path.Combine(bundled, name);
            return !IsUsable(installed) && IsUsable(shipped) ? shipped : installed;
        }

        private static bool IsUsable(string path) => SafeFileLength(path) > 0;

        // Download URLs — use GitHub API for reliable latest release resolution
        private const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
        private const string YtDlpNightlyUrl = "https://github.com/yt-dlp/yt-dlp-nightly-builds/releases/latest/download/yt-dlp.exe";
        private const string DenoUrl = "https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip";
        // aria2 releases rarely, so the version and its checksum are pinned.
        private const string Aria2Url = "https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip";
        private const string Aria2Sha256 = "67d015301eef0b612191212d564c5bb0a14b5b9c4796b76454276a4d28d9b288";
        // Primary: STATIC GPL build — ffmpeg.exe/ffprobe.exe are self-contained and run
        // without any sidecar DLLs. This matches our extraction strategy (we pull only the
        // two executables). Do NOT use the "-shared" build as primary: its executables depend
        // on avcodec-*.dll etc. that would have to be extracted alongside, or the exe fails to
        // launch (STATUS_DLL_NOT_FOUND).
        private const string FFmpegUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";
        // Fallback: shared build. Only usable because ExtractFFmpegAsync also extracts the
        // accompanying DLLs; kept purely as a secondary source if the static download fails.
        private const string FFmpegFallbackUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl-shared.zip";
        private const string FFmpegSecondFallbackUrl = "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";

        // Professional retry configuration
        private const int MaxDownloadRetries = 3;
        private const int InitialBackoffSeconds = 2;
        private const int MaxBackoffSeconds = 30;
        private const int DownloadTimeoutSeconds = 120; // Inactivity, not total transfer duration.

        private readonly IProcessRunner _processRunner;
        private readonly SemaphoreSlim _installGate = new(1, 1);

        public async Task EnsureYtDlpAsync(CancellationToken cancellationToken)
        {
            await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (IsUsable(LocalYtDlpPath)) return;
                if (IsYtDlpAvailable)
                {
                    // yt-dlp replaces its own file when it updates, so it needs a writable copy.
                    Directory.CreateDirectory(ToolsPath);
                    var temporary = LocalYtDlpPath + ".tmp";
                    File.Copy(YtDlpPath, temporary, overwrite: true);
                    File.Move(temporary, LocalYtDlpPath, overwrite: true);
                }
                else await InstallYtDlpAsync(cancellationToken).ConfigureAwait(false);
            }
            finally { _installGate.Release(); }
        }

        /// <summary>
        /// Prepares every tool in the background so the first download does not wait. Each tool is
        /// independent: one failure does not stop the others, and features ask again when they need a tool.
        /// </summary>
        /// <returns>Names of the tools that could not be prepared.</returns>
        public async Task<IReadOnlyList<string>> PrepareAllAsync(CancellationToken cancellationToken = default)
        {
            var missing = new List<string>();
            foreach (var (name, prepare) in new (string, Func<CancellationToken, Task>)[]
            {
                ("yt-dlp", EnsureYtDlpAsync), ("FFmpeg", EnsureFFmpegAsync), ("aria2", EnsureAria2Async), ("Deno", EnsureDenoAsync)
            })
            {
                try { await prepare(cancellationToken).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Debug.WriteLine($"{name} is not ready: {ex.Message}");
                    missing.Add(name);
                }
            }
            return missing;
        }

        public Task EnsureAria2Async(CancellationToken cancellationToken) =>
            EnsureZippedToolAsync("aria2", "aria2c.exe", () => IsAria2Available, cancellationToken);

        public Task EnsureDenoAsync(CancellationToken cancellationToken) =>
            EnsureZippedToolAsync("Deno", "deno.exe", () => IsDenoAvailable, cancellationToken);

        private DateTime _denoRetryAfter;

        /// <summary>Installs Deno when possible. Video downloads continue without it, with fewer formats.</summary>
        public async Task TryEnsureDenoAsync(CancellationToken cancellationToken)
        {
            if (IsDenoAvailable || DateTime.UtcNow < _denoRetryAfter) return;
            try { await EnsureDenoAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _denoRetryAfter = DateTime.UtcNow.AddMinutes(10);
                StatusChanged?.Invoke(this, "Deno is not available. Some video qualities may be missing.");
            }
        }

        /// <summary>Downloads a fresh copy of aria2 and Deno, replacing any existing one.</summary>
        public async Task ReinstallHelpersAsync(CancellationToken cancellationToken = default)
        {
            await EnsureZippedToolAsync("aria2", "aria2c.exe", () => false, cancellationToken).ConfigureAwait(false);
            await EnsureZippedToolAsync("Deno", "deno.exe", () => false, cancellationToken).ConfigureAwait(false);
        }

        private async Task EnsureZippedToolAsync(string name, string executable, Func<bool> ready, CancellationToken cancellationToken)
        {
            await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (ready()) return;
                Directory.CreateDirectory(ToolsPath);
                StatusChanged?.Invoke(this, $"Downloading {name}...");
                var archivePath = Path.Combine(ToolsPath, executable + ".zip");
                var temporary = Path.Combine(ToolsPath, executable + ".tmp");
                try
                {
                    var url = name == "Deno" ? DenoUrl : Aria2Url;
                    await DownloadWithRetryAsync(url, archivePath, name, cancellationToken).ConfigureAwait(false);
                    var expected = name == "Deno"
                        ? FindSha256(await DownloadTextAsync(DenoUrl + ".sha256sum", cancellationToken).ConfigureAwait(false))
                        : Aria2Sha256;
                    await VerifySha256Async(archivePath, expected, name, cancellationToken).ConfigureAwait(false);
                    using (var archive = ZipFile.OpenRead(archivePath))
                    {
                        var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals(executable, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidDataException($"The {name} archive did not contain {executable}.");
                        entry.ExtractToFile(temporary, overwrite: true);
                    }
                    File.Move(temporary, Path.Combine(ToolsPath, executable), overwrite: true);
                    StatusChanged?.Invoke(this, $"{name} installed.");
                }
                finally
                {
                    CleanupTempFile(archivePath);
                    CleanupTempFile(temporary);
                }
            }
            finally { _installGate.Release(); }
        }

        /// <summary>
        /// Reads a SHA-256 value from a checksum file. With an asset name, only the line for that asset counts.
        /// </summary>
        internal static string? FindSha256(string text, string? asset = null)
        {
            foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (asset != null && !line.EndsWith(" " + asset, StringComparison.Ordinal) &&
                    !line.EndsWith("*" + asset, StringComparison.Ordinal)) continue;
                var match = System.Text.RegularExpressions.Regex.Match(line, @"\b[0-9A-Fa-f]{64}\b");
                if (match.Success) return match.Value;
            }
            return null;
        }

        private static async Task VerifySha256Async(string path, string? expected, string toolName, CancellationToken cancellationToken)
        {
            if (expected == null) throw new InvalidDataException($"No published checksum was found for {toolName}.");
            await using var stream = File.OpenRead(path);
            var actual = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The {toolName} download does not match its published checksum.");
        }

        private static async Task<string> DownloadTextAsync(string url, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            return await CreateHttpClient().GetStringAsync(url, timeout.Token).ConfigureAwait(false);
        }

        public ToolsManager(IProcessRunner processRunner)
        {
            _processRunner = processRunner;
        }

        public event EventHandler<ToolDownloadProgress>? ProgressChanged;
        public event EventHandler<string>? StatusChanged;

        /// <summary>
        /// Checks if yt-dlp is installed and available.
        /// </summary>
        public bool IsYtDlpAvailable => IsUsable(YtDlpPath);

        /// <summary>Checks if aria2, the backup engine for files and torrents, is available.</summary>
        public bool IsAria2Available => IsUsable(Aria2Path);

        /// <summary>Checks if Deno, which yt-dlp needs for full YouTube format lists, is available.</summary>
        public bool IsDenoAvailable => IsUsable(DenoPath);

        /// <summary>
        /// Checks if FFmpeg is installed and available.
        /// </summary>
        public bool IsFFmpegAvailable => IsUsable(FFmpegPath);

        /// <summary>
        /// Checks if all required tools are available.
        /// </summary>
        public bool AreAllToolsAvailable => IsYtDlpAvailable && IsFFmpegAvailable;

        /// <summary>
        /// Ensures all tools are downloaded and available with retry logic.
        /// </summary>
        public async Task EnsureToolsAsync(CancellationToken cancellationToken = default)
        {
            await EnsureYtDlpAsync(cancellationToken).ConfigureAwait(false);
            await EnsureFFmpegAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task EnsureFFmpegAsync(CancellationToken cancellationToken)
        {
            await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!IsFFmpegAvailable || !File.Exists(FFprobePath))
                    await InstallFFmpegAsync(cancellationToken).ConfigureAwait(false);
            }
            finally { _installGate.Release(); }
        }

        /// <summary>
        /// Downloads yt-dlp executable with retry logic.
        /// </summary>
        public async Task DownloadYtDlpAsync(CancellationToken cancellationToken = default)
        {
            await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { await InstallYtDlpAsync(cancellationToken).ConfigureAwait(false); }
            finally { _installGate.Release(); }
        }

        private async Task InstallYtDlpAsync(CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(ToolsPath);
            var temporary = LocalYtDlpPath + ".tmp";
            StatusChanged?.Invoke(this, "Downloading yt-dlp...");

            try
            {
                foreach (var url in new[] { YtDlpUrl, YtDlpNightlyUrl })
                {
                    try
                    {
                        await DownloadWithRetryAsync(url, temporary, "yt-dlp", cancellationToken);
                        var sums = await DownloadTextAsync(url[..(url.LastIndexOf('/') + 1)] + "SHA2-256SUMS", cancellationToken);
                        await VerifySha256Async(temporary, FindSha256(sums, "yt-dlp.exe"), "yt-dlp", cancellationToken);
                        break;
                    }
                    catch (Exception ex) when (url == YtDlpUrl && !cancellationToken.IsCancellationRequested)
                    {
                        StatusChanged?.Invoke(this, $"yt-dlp download failed ({ex.Message}), trying the nightly build...");
                    }
                }
                File.Move(temporary, LocalYtDlpPath, overwrite: true);
                StatusChanged?.Invoke(this, "yt-dlp downloaded successfully!");
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(this, $"Failed to download yt-dlp after {MaxDownloadRetries} retries: {ex.Message}");
                throw;
            }
            finally { CleanupTempFile(temporary); }
        }

        /// <summary>
        /// Downloads and extracts FFmpeg with retry logic and fallback URLs.
        /// </summary>
        public async Task DownloadFFmpegAsync(CancellationToken cancellationToken = default)
        {
            await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { await InstallFFmpegAsync(cancellationToken).ConfigureAwait(false); }
            finally { _installGate.Release(); }
        }

        private async Task InstallFFmpegAsync(CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(ToolsPath);
            StatusChanged?.Invoke(this, "Downloading FFmpeg...");

            var tempZipPath = Path.Combine(ToolsPath, "ffmpeg-temp.zip");

            try
            {
                // Try primary URL first, fall back to secondary on failure
                var downloaded = false;
                Exception? lastException = new InvalidOperationException("No download URLs available");

                foreach (var url in new[] { FFmpegUrl, FFmpegFallbackUrl, FFmpegSecondFallbackUrl })
                {
                    try
                    {
                        await DownloadWithRetryAsync(url, tempZipPath, "FFmpeg", cancellationToken);
                        StatusChanged?.Invoke(this, "Extracting FFmpeg...");
                        await ExtractFFmpegAsync(tempZipPath, cancellationToken);
                        downloaded = true;
                        break;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        lastException = ex;
                        StatusChanged?.Invoke(this, $"FFmpeg download failed ({ex.Message}), trying another source...");
                    }
                }

                if (!downloaded)
                    throw lastException;

                StatusChanged?.Invoke(this, "FFmpeg installed successfully!");
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(this, $"Failed to download FFmpeg: {ex.Message}");
                throw;
            }
            finally
            {
                CleanupTempFile(tempZipPath);
            }
        }

        /// <summary>
        /// Downloads file with exponential backoff retry on transient failures.
        /// </summary>
        private async Task DownloadWithRetryAsync(
            string url,
            string destination,
            string toolName,
            CancellationToken cancellationToken)
        {
            int attempt = 0;
            while (attempt <= MaxDownloadRetries)
            {
                try
                {
                    await DownloadWithProgressAsync(url, destination, toolName, cancellationToken);
                    return;
                }
                catch (Exception ex) when (attempt < MaxDownloadRetries && IsTransientError(ex))
                {
                    attempt++;
                    var backoffSeconds = Math.Min(
                        InitialBackoffSeconds * (int)Math.Pow(2, attempt - 1),
                        MaxBackoffSeconds);

                    StatusChanged?.Invoke(this, 
                        $"Transient error downloading {toolName}: {ex.Message}. Retry {attempt}/{MaxDownloadRetries} in {backoffSeconds}s...");

                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // Non-transient error or max retries exceeded
                    throw new InvalidOperationException(
                        $"Failed to download {toolName} from {url}: {ex.Message}", ex);
                }
            }
        }

        private async Task DownloadWithProgressAsync(
            string url,
            string destination,
            string toolName,
            CancellationToken cancellationToken)
        {
            var httpClient = CreateHttpClient();

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(DownloadTimeoutSeconds));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            try
            {
                using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token);
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength ?? 0;
                var downloadedBytes = 0L;

                await using var contentStream = await response.Content.ReadAsStreamAsync(linkedCts.Token);
                await using var fileStream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                int bytesRead;

                while ((bytesRead = await contentStream.ReadAsync(buffer, linkedCts.Token)) > 0)
                {
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(DownloadTimeoutSeconds));
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), linkedCts.Token);
                    downloadedBytes += bytesRead;

                    if (totalBytes > 0)
                    {
                        ProgressChanged?.Invoke(this, new ToolDownloadProgress
                        {
                            ToolName = toolName,
                            Percentage = (double)downloadedBytes / totalBytes * 100,
                            DownloadedBytes = downloadedBytes,
                            TotalBytes = totalBytes
                        });
                    }
                }
                if (downloadedBytes == 0 || (totalBytes > 0 && downloadedBytes != totalBytes))
                    throw new IOException($"Incomplete {toolName} download.");
            }
            catch (OperationCanceledException ex) when (timeoutCts.Token.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"No data received for {DownloadTimeoutSeconds} seconds while downloading {toolName}. " +
                    "Check your internet connection or try again later.", ex);
            }
        }

        /// <summary>
        /// Determines if a download error is worth retrying: everything except a clear refusal
        /// by the server or a local problem such as a full disk.
        /// </summary>
        internal static bool IsTransientError(Exception ex) => ex switch
        {
            TimeoutException => true,
            HttpRequestException { StatusCode: { } status } => (int)status >= 500 || (int)status is 408 or 429,
            HttpRequestException => true,
            IOException io => (io.HResult & 0xFFFF) is not (0x70 or 0x27),
            _ => false
        };

        private static void CleanupTempFile(string filePath)
        {
            if (File.Exists(filePath))
            {
                try 
                { 
                    File.Delete(filePath); 
                }
                catch (Exception ex)
                {
                    // Log but don't throw — temp file cleanup failures should not block
                    System.Diagnostics.Debug.WriteLine($"Failed to cleanup temp file {filePath}: {ex.Message}");
                }
            }
        }


        private async Task ExtractFFmpegAsync(string zipPath, CancellationToken cancellationToken)
        {
            await Task.Run(() =>
            {
                using var archive = ZipFile.OpenRead(zipPath);

                var foundFFmpeg = false;
                var foundFFprobe = false;

                foreach (var entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Look for ffmpeg.exe and ffprobe.exe in the bin folder
                    var fileName = Path.GetFileName(entry.FullName);
                    if (string.IsNullOrEmpty(fileName)) continue; // directory entry

                    if (fileName.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.ExtractToFile(Path.Combine(ToolsPath, "ffmpeg.exe"), overwrite: true);
                        foundFFmpeg = true;
                    }
                    else if (fileName.Equals("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        entry.ExtractToFile(Path.Combine(ToolsPath, "ffprobe.exe"), overwrite: true);
                        foundFFprobe = true;
                    }
                    else if (fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        // "-shared" builds ship the runtime DLLs (avcodec, avformat, ...) that
                        // the executables load at startup. Extract them next to the exes so a
                        // shared build is also usable; static builds simply have no DLLs here.
                        entry.ExtractToFile(Path.Combine(ToolsPath, fileName), overwrite: true);
                    }
                }

                // Fail loudly if the archive layout changed — otherwise IsFFmpegAvailable stays
                // false while we falsely report "installed successfully".
                if (!foundFFmpeg)
                {
                    throw new InvalidOperationException(
                        "FFmpeg archive did not contain ffmpeg.exe — the download may be corrupt or the build layout changed.");
                }

                if (!foundFFprobe)
                {
                    StatusChanged?.Invoke(this, "Warning: ffprobe.exe not found in FFmpeg archive — media probing may be unavailable.");
                }
            }, cancellationToken);
        }

        /// <summary>
        /// Updates yt-dlp to the latest version.
        /// </summary>
        /// <returns>False when the update could not be completed. The existing copy stays usable.</returns>
        public async Task<bool> UpdateYtDlpAsync(CancellationToken cancellationToken = default)
        {
            if (!IsYtDlpAvailable)
            {
                await DownloadYtDlpAsync(cancellationToken);
                return true;
            }
            await EnsureYtDlpAsync(cancellationToken).ConfigureAwait(false);
            // The file must not be replaced twice at the same time.
            await _installGate.WaitAsync(cancellationToken).ConfigureAwait(false);

            StatusChanged?.Invoke(this, "Updating yt-dlp...");

            try
            {
                // Begin BOTH async reads before awaiting exit. The previous code awaited
                // WaitForExitAsync first and only then read stderr: yt-dlp writes far more
                // than the ~4 KB OS pipe buffer during -U, blocks in write(), and never
                // exits - a guaranteed permanent hang.
                var run = await _processRunner.RunAsync(
                    new ProcessStartInfo { FileName = YtDlpPath, Arguments = "-U" },
                    timeoutSeconds: 180,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                // yt-dlp leaves the file untouched when it is already current. Without this the
                // age check would start an update before every single download.
                if (run.ExitCode == 0)
                {
                    try { File.SetLastWriteTimeUtc(YtDlpPath, DateTime.UtcNow); } catch (IOException) { }
                    StatusChanged?.Invoke(this, "yt-dlp updated successfully!");
                }
                else
                {
                    StatusChanged?.Invoke(this,
                        $"yt-dlp update failed: {string.Join('\n', run.StdErr)}");
                }
                return run.ExitCode == 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke(this, $"Failed to update yt-dlp: {ex.Message}");
                return false;
            }
            finally { _installGate.Release(); }
        }

        /// <summary>
        /// Gets the version of yt-dlp, or null when it cannot be determined.
        /// </summary>
        public async Task<string?> GetYtDlpVersionAsync()
        {
            if (!IsYtDlpAvailable) return null;

            try
            {
                var run = await _processRunner.RunAsync(
                    new ProcessStartInfo { FileName = YtDlpPath, Arguments = "--version" },
                    timeoutSeconds: 15,
                    cancellationToken: CancellationToken.None).ConfigureAwait(false);

                if (run.ExitCode != 0)
                    return null;

                var version = string.Join('\n', run.StdOut).Trim();
                return string.IsNullOrWhiteSpace(version) ? null : version;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Gets the first line of <c>ffmpeg -version</c>, or null when unavailable.
        /// </summary>
        public async Task<string?> GetFFmpegVersionAsync()
        {
            if (!IsFFmpegAvailable) return null;

            try
            {
                var run = await _processRunner.RunAsync(
                    new ProcessStartInfo { FileName = FFmpegPath, Arguments = "-version" },
                    timeoutSeconds: 15,
                    cancellationToken: CancellationToken.None).ConfigureAwait(false);

                if (run.ExitCode != 0)
                    return null;

                return run.StdOut.FirstOrDefault()?.Trim();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Runs yt-dlp and FFmpeg and reports whether each one is present AND executable.
        /// </summary>
        /// <remarks>
        /// <see cref="IsYtDlpAvailable"/> only checks that the file exists and is non-empty,
        /// which a corrupt file passes. Downloads are verified against published checksums;
        /// executing --version also covers files damaged or blocked after installation.
        /// </remarks>
        public async Task<ToolHealthReport> DiagnoseAsync(CancellationToken cancellationToken = default)
        {
            var report = new ToolHealthReport();

            report.YtDlpPath = YtDlpPath;
            report.FFmpegPath = FFmpegPath;

            if (!File.Exists(YtDlpPath))
            {
                report.YtDlpStatus = ToolStatus.Missing;
            }
            else
            {
                var length = SafeFileLength(YtDlpPath);
                report.YtDlpSizeBytes = length;
                if (length <= 0)
                {
                    report.YtDlpStatus = ToolStatus.Corrupt;
                }
                else
                {
                    var version = await GetYtDlpVersionAsync().ConfigureAwait(false);
                    report.YtDlpVersion = version;
                    report.YtDlpStatus = version is null ? ToolStatus.NotExecutable : ToolStatus.Ready;
                }
            }

            if (!File.Exists(FFmpegPath))
            {
                report.FFmpegStatus = ToolStatus.Missing;
            }
            else
            {
                var length = SafeFileLength(FFmpegPath);
                report.FFmpegSizeBytes = length;
                if (length <= 0)
                {
                    report.FFmpegStatus = ToolStatus.Corrupt;
                }
                else
                {
                    var version = await GetFFmpegVersionAsync().ConfigureAwait(false);
                    report.FFmpegVersion = version;
                    report.FFmpegStatus = version is null ? ToolStatus.NotExecutable : ToolStatus.Ready;
                }
            }

            (report.Aria2Status, report.Aria2Version) = await ProbeAsync(Aria2Path, cancellationToken).ConfigureAwait(false);
            (report.DenoStatus, report.DenoVersion) = await ProbeAsync(DenoPath, cancellationToken).ConfigureAwait(false);

            return report;
        }

        private async Task<(ToolStatus Status, string? Version)> ProbeAsync(string path, CancellationToken cancellationToken)
        {
            if (!File.Exists(path)) return (ToolStatus.Missing, null);
            if (SafeFileLength(path) == 0) return (ToolStatus.Corrupt, null);
            try
            {
                var run = await _processRunner.RunAsync(new ProcessStartInfo { FileName = path, Arguments = "--version" },
                    timeoutSeconds: 15, cancellationToken: cancellationToken).ConfigureAwait(false);
                return run.ExitCode == 0 ? (ToolStatus.Ready, run.StdOut.FirstOrDefault()?.Trim()) : (ToolStatus.NotExecutable, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { return (ToolStatus.NotExecutable, null); }
        }

        private static long SafeFileLength(string path)
        {
            try
            {
                return new FileInfo(path).Length;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Deletes all downloaded tools.
        /// </summary>
        public void CleanupTools()
        {
            try
            {
                if (Directory.Exists(ToolsPath))
                {
                    Directory.Delete(ToolsPath, recursive: true);
                }
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        private static HttpClient CreateHttpClient()
        {
            // Reuse the shared HttpClient — creating per-call instances causes socket exhaustion.
            var client = Helpers.HttpHelper.SharedClient;
            return client;
        }
    }

    /// <summary>
    /// Health of a single external tool.
    /// </summary>
    public enum ToolStatus
    {
        /// <summary>Present, non-empty, and executes correctly.</summary>
        Ready,

        /// <summary>File does not exist at the expected path.</summary>
        Missing,

        /// <summary>File exists but is zero length (truncated download).</summary>
        Corrupt,

        /// <summary>File exists and is non-empty, but running it failed.</summary>
        NotExecutable
    }

    /// <summary>
    /// Result of probing yt-dlp and FFmpeg. Used by the Settings ▸ Tools tab and by the
    /// "copy diagnostics" action on a failed download.
    /// </summary>
    public sealed class ToolHealthReport
    {
        /// <summary>Resolved yt-dlp path.</summary>
        public string YtDlpPath { get; set; } = string.Empty;

        /// <summary>Resolved FFmpeg path.</summary>
        public string FFmpegPath { get; set; } = string.Empty;

        /// <summary>aria2 health. It is the backup engine for files and torrents.</summary>
        public ToolStatus Aria2Status { get; set; } = ToolStatus.Missing;
        public string? Aria2Version { get; set; }

        /// <summary>Deno health. yt-dlp needs it for full YouTube format lists.</summary>
        public ToolStatus DenoStatus { get; set; } = ToolStatus.Missing;
        public string? DenoVersion { get; set; }

        /// <summary>yt-dlp health.</summary>
        public ToolStatus YtDlpStatus { get; set; } = ToolStatus.Missing;

        /// <summary>FFmpeg health.</summary>
        public ToolStatus FFmpegStatus { get; set; } = ToolStatus.Missing;

        /// <summary>Reported yt-dlp version, or null when it could not be read.</summary>
        public string? YtDlpVersion { get; set; }

        /// <summary>Reported FFmpeg version line, or null.</summary>
        public string? FFmpegVersion { get; set; }

        /// <summary>Size of the yt-dlp binary in bytes, or 0.</summary>
        public long YtDlpSizeBytes { get; set; }

        /// <summary>Size of the FFmpeg binary in bytes, or 0.</summary>
        public long FFmpegSizeBytes { get; set; }

        /// <summary>True when every tool is usable.</summary>
        public bool AllReady => YtDlpStatus == ToolStatus.Ready && FFmpegStatus == ToolStatus.Ready &&
            Aria2Status == ToolStatus.Ready && DenoStatus == ToolStatus.Ready;

        /// <summary>Human-readable multi-line summary suitable for the clipboard.</summary>
        public string ToDisplayString() =>
            $"""
            SwiftGrab tool diagnostics
            ===========================
            yt-dlp   : {YtDlpStatus}
                        path    : {YtDlpPath}
                        version : {YtDlpVersion ?? "(unavailable)"}
                        size    : {YtDlpSizeBytes:N0} bytes
            ffmpeg   : {FFmpegStatus}
                        path    : {FFmpegPath}
                        version : {FFmpegVersion ?? "(unavailable)"}
                        size    : {FFmpegSizeBytes:N0} bytes
            aria2    : {Aria2Status} {Aria2Version}
            Deno     : {DenoStatus} {DenoVersion}

            Overall  : {(AllReady ? "READY" : "ATTENTION REQUIRED")}
            """;
    }

    /// <summary>
    /// Progress information for tool downloads.
    /// </summary>
    public class ToolDownloadProgress
    {
        public string ToolName { get; set; } = "";
        public double Percentage { get; set; }
        public long DownloadedBytes { get; set; }
        public long TotalBytes { get; set; }

        public string ProgressText => $"{ToolName}: {Percentage:F1}%";
        
        public string SizeText
        {
            get
            {
                var downloaded = FormatSize(DownloadedBytes);
                var total = FormatSize(TotalBytes);
                return $"{downloaded} / {total}";
            }
        }

        private static string FormatSize(long bytes)
        {
            return bytes switch
            {
                < 1024 => $"{bytes} B",
                < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
                < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
                _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
            };
        }
    }
}
