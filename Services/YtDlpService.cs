using Microsoft.Extensions.Logging;
using SwiftGrab.Models;
using SwiftGrab.Services.VideoDownload;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services;

/// <summary>Optional refinements for one yt-dlp download.</summary>
/// <param name="Sort">yt-dlp format preference list.</param>
/// <param name="AudioFormat">mp3 or m4a, for audio-only downloads.</param>
/// <param name="ExpectAudio">False only when the user explicitly chose a video-only stream.</param>
/// <param name="Referrer">Page that linked to the media.</param>
public sealed record VideoOptions(string? Sort = null, string AudioFormat = "mp3", bool ExpectAudio = true, string? Referrer = null);

/// <summary>
/// Wraps the yt-dlp command-line tool for video extraction and download.
/// </summary>
/// <remarks>
/// Design notes:
/// <list type="bullet">
/// <item>All process execution goes through <see cref="IProcessRunner"/> so this class is
/// unit-testable without yt-dlp installed.</item>
/// <item>YouTube requests walk <see cref="YouTubeClientLadder"/> rather than using one
/// hardcoded client list, because most YouTube clients now require a PO token for the
/// actual media fetch.</item>
/// <item>Failure handling delegates to <see cref="YtDlpErrorClassifier"/>; retry decisions
/// come from the classified failure, never from the bare exit code.</item>
/// </list>
/// </remarks>
public class YtDlpService
{
    private static string YtDlpPath => ToolsManager.YtDlpPath;
    private static string FFmpegPath => ToolsManager.FFmpegPath;

    /// <summary>
    /// Cached winning ladder rung. Keyed by video ID where known, plus a global bucket
    /// used when we cannot identify the video, so a working client is not rediscovered
    /// on every single download.
    /// </summary>
    private static readonly ConcurrentDictionary<string, int> ClientRungCache = new();

    private const string GlobalCacheKey = "*";

    /// <summary>
    /// Parses yt-dlp progress lines such as
    /// <c>[download]  45.2% of ~100.00MiB at 5.23MiB/s ETA 00:10</c>.
    /// </summary>
    private static readonly Regex ProgressRegex = new(
        @"\[download\]\s+(\d+\.?\d*)%\s+of\s+~?(\d+\.?\d*)([\w]+)" +
        @"(?:\s+at\s+(.+?)\s+ETA\s+(.+)|\s+in\s+(\d+:\d+))?",
        RegexOptions.Compiled);

    private readonly ToolsManager _toolsManager;
    private readonly IProcessRunner _processRunner;
    private readonly bool _skipToolProvisioning;
    private bool _ignoreCookies;

    /// <summary>Checks and repairs the soundtrack of finished videos. Tests replace it.</summary>
    internal MediaFinalizer? Finalizer { get; init; }

    private MediaFinalizer? ActiveFinalizer => Finalizer ??
        (!_skipToolProvisioning && IsFFmpegAvailable && File.Exists(ToolsManager.FFprobePath)
            ? new MediaFinalizer(_processRunner, FFmpegPath, ToolsManager.FFprobePath) : null);

    public YtDlpService(ToolsManager toolsManager, IProcessRunner processRunner)
        : this(toolsManager, processRunner, skipToolProvisioning: false)
    {
    }

    /// <summary>
    /// Test-only constructor. <paramref name="skipToolProvisioning"/> suppresses the
    /// yt-dlp/FFmpeg download that would otherwise fire when the binaries are absent,
    /// which lets tests exercise argument construction and the client ladder without
    /// network access or an installed toolchain.
    /// </summary>
    internal YtDlpService(ToolsManager toolsManager, IProcessRunner processRunner, bool skipToolProvisioning)
    {
        _toolsManager = toolsManager;
        _processRunner = processRunner;
        _skipToolProvisioning = skipToolProvisioning;
    }

    public event EventHandler<string>? StatusChanged;
    public event EventHandler<VideoDownloadProgress>? ProgressChanged;

    /// <summary>Raised when a download fails, carrying a classification of the cause.</summary>
    public event EventHandler<YtDlpFailure>? DownloadFailed;

    public bool IsAvailable => _toolsManager.IsYtDlpAvailable;

    public bool IsFFmpegAvailable => _toolsManager.IsFFmpegAvailable;

    // ---------------------------------------------------------------- settings

    /// <summary>Replaces the saved settings in tests.</summary>
    internal AppSettings? SettingsOverride { get; init; }

    private AppSettings Settings => SettingsOverride ?? SettingsService.CurrentSettings;

    private int GetDownloadTimeoutSeconds() => Settings.VideoDownloadTimeoutSeconds;

    private int GetMaxRetryAttempts() => Settings.VideoDownloadMaxRetries;

    private (int initial, int max) GetBackoffConfig() =>
        (Settings.VideoDownloadRetryBackoffSeconds, Settings.VideoDownloadMaxBackoffSeconds);

    private bool IsDiagnosticsEnabled() => Settings.EnableVideoDownloadDiagnostics;

    // ---------------------------------------------------------------- tool lifecycle

    public async Task EnsureToolsAsync(CancellationToken cancellationToken = default)
    {
        StatusChanged?.Invoke(this, "Ensuring video tools are ready...");
        await _toolsManager.EnsureToolsAsync(cancellationToken).ConfigureAwait(false);
        StatusChanged?.Invoke(this, "Tools ready.");
    }

    public async Task<bool> TryUpdateYtDlpAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
            return false;

        try
        {
            StatusChanged?.Invoke(this, "Updating yt-dlp to latest version...");
            return await _toolsManager.UpdateYtDlpAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(this, $"yt-dlp update failed: {ex.Message}");
        }

        return false;
    }

    private static DateTime _lastRefresh;
    private static DateTime _lastToolChange;

    /// <summary>Updates yt-dlp after a failure.</summary>
    /// <param name="since">When the failed attempt began.</param>
    /// <returns>True when a different version was installed after that moment, so trying again makes sense.</returns>
    public async Task<bool> RefreshToolAsync(DateTime since, CancellationToken cancellationToken)
    {
        if (_skipToolProvisioning) return false;
        if (_lastToolChange > since) return true;
        // A batch of broken links must not check for updates once per link.
        if (DateTime.UtcNow - _lastRefresh < TimeSpan.FromMinutes(30)) return false;
        _lastRefresh = DateTime.UtcNow;
        var before = await _toolsManager.GetYtDlpVersionAsync().ConfigureAwait(false);
        if (before == null) await _toolsManager.DownloadYtDlpAsync(cancellationToken).ConfigureAwait(false);
        else await TryUpdateYtDlpAsync(cancellationToken).ConfigureAwait(false);
        var after = await _toolsManager.GetYtDlpVersionAsync().ConfigureAwait(false);
        if (after == null || after == before) return false;
        _lastToolChange = DateTime.UtcNow;
        return true;
    }

    /// <summary>Checks the sound of a video that another engine saved.</summary>
    /// <returns>A note for the user, or null when the file has sound or could not be checked.</returns>
    internal async Task<string?> CheckSavedVideoAsync(string path, CancellationToken cancellationToken) =>
        ActiveFinalizer is { } finalizer && await finalizer.EnsureAudioAsync(path,
            _ => Task.FromResult<string?>(null), cancellationToken).ConfigureAwait(false) == AudioCheck.SourceIsSilent
            ? SilentNote : null;

    private const string SilentNote = "the source has no audio track";

    /// <summary>
    /// Ensures yt-dlp is present and current. Called at startup.
    /// </summary>
    public async Task EnsureYtDlpUpToDateAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAvailable)
        {
            StatusChanged?.Invoke(this, "yt-dlp not found — downloading...");
            await _toolsManager.EnsureYtDlpAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var intervalDays = Settings.ToolUpdateIntervalDays;
        if (intervalDays <= 0)
            return; // auto-update disabled by user

        try
        {
            var fileInfo = new FileInfo(YtDlpPath);
            if (fileInfo.Exists &&
                (DateTime.UtcNow - fileInfo.LastWriteTimeUtc).TotalDays >= intervalDays)
            {
                StatusChanged?.Invoke(this, "yt-dlp is outdated — updating...");
                await TryUpdateYtDlpAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort at startup; must never block or break app launch.
        }
    }

    // ---------------------------------------------------------------- extraction

    /// <summary>
    /// Extracts video metadata, walking the client ladder until one succeeds.
    /// </summary>
    public async Task<VideoInfo> ExtractInfoAsync(string url, CancellationToken cancellationToken = default,
        string? referrer = null)
    {
        if (!_skipToolProvisioning)
        {
            await EnsureYtDlpUpToDateAsync(cancellationToken).ConfigureAwait(false);
            // Without a JavaScript runtime YouTube lists only a few low-quality formats.
            if (IsYouTubeUrl(url)) await _toolsManager.TryEnsureDenoAsync(cancellationToken).ConfigureAwait(false);
        }

        var info = new VideoInfo { PageUrl = url };

        if (!IsAvailable && !_skipToolProvisioning)
        {
            info.ErrorMessage = "yt-dlp is not available. Repair the tools in Settings.";
            return info;
        }

        YtDlpFailure? lastFailure = null;

        foreach (var rung in Clients(url))
        {
            cancellationToken.ThrowIfCancellationRequested();

            StatusChanged?.Invoke(this, $"Extracting video information ({rung.Id})...");
            var result = await RunExtractOnceAsync(url, rung, referrer, cancellationToken).ConfigureAwait(false);

            if (!result.Ok && DropUnreadableCookies(result.ExitCode, result.Stderr))
                result = await RunExtractOnceAsync(url, rung, referrer, cancellationToken).ConfigureAwait(false);

            if (!result.Ok)
            {
                lastFailure = YtDlpErrorClassifier.Classify(result.ExitCode, result.Stderr);

                if (!IsYouTubeUrl(url) || lastFailure.Kind is YtDlpFailureKind.InvalidArguments or YtDlpFailureKind.ToolUnavailable)
                    break; // no other client will help

                continue;
            }

            var parsed = ParseInfoJson(url, result.Stdout);
            if (parsed is null)
            {
                lastFailure = YtDlpErrorClassifier.Describe(YtDlpFailureKind.Unknown, "empty extraction output");
                continue;
            }

            if (parsed.Formats.Count == 0)
            {
                lastFailure = YtDlpErrorClassifier.Describe(YtDlpFailureKind.FormatUnavailable);
                continue;
            }

            // Cache the winning rung so later downloads skip the ladder.
            RememberRung(url, rung.Id);

            parsed.ErrorMessage = null;
            StatusChanged?.Invoke(this, $"Found {parsed.Formats.Count} formats");
            return parsed;
        }

        var failure = lastFailure ?? YtDlpErrorClassifier.Describe(YtDlpFailureKind.Unknown);
        info.ErrorMessage = failure.Message;
        return info;
    }

    private async Task<(bool Ok, string[] Stdout, string[] Stderr, int ExitCode)> RunExtractOnceAsync(
        string url,
        YtDlpClientProfile rung,
        string? referrer,
        CancellationToken cancellationToken)
    {
        var settings = Settings;
        var args = YtDlpArguments.BuildForExtraction(new YtDlpInvocation
        {
            Url = url,
            FormatSelector = "unused-for-extraction",
            Referrer = referrer,
            OutputPathWithoutExtension = "unused-for-extraction",
            PlayerClient = IsYouTubeUrl(url) && rung.Id != "default" ? rung.Id : null,
            FFmpegDirectory = IsFFmpegAvailable ? Path.GetDirectoryName(FFmpegPath) : null,
            DenoPath = _toolsManager.IsDenoAvailable ? ToolsManager.DenoPath : null,
            CookieBrowser = _ignoreCookies ? null : settings.CookieBrowser,
            CookieProfile = settings.CookieProfile,
            AllowInsecureCertificates = settings.AllowInsecureCertificates
        });

        try
        {
            var run = await _processRunner.RunAsync(
                new ProcessStartInfo { FileName = YtDlpPath, Arguments = args },
                timeoutSeconds: 120,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            return (run.ExitCode == YtDlpExitCode.Success, run.StdOut.ToArray(), run.StdErr.ToArray(), run.ExitCode);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, Array.Empty<string>(), new[] { ex.Message }, YtDlpExitCode.GenericFailure);
        }
    }

    // ---------------------------------------------------------------- download

    /// <summary>
    /// Downloads a video, retrying transient failures and escalating the client ladder
    /// when the failure indicates the current Innertube client is being refused.
    /// </summary>
    public async Task<VideoDownloadResult> DownloadAsync(
        string url,
        string outputPath,
        string? formatId = null,
        int? maxHeight = null,
        bool audioOnly = false,
        CancellationToken cancellationToken = default,
        VideoOptions? options = null)
    {
        options ??= new VideoOptions();
        var result = new VideoDownloadResult { OutputPath = outputPath };
        var startTime = DateTime.UtcNow;

        if (!_skipToolProvisioning)
        {
            await _toolsManager.EnsureYtDlpAsync(cancellationToken).ConfigureAwait(false);
            if (IsYouTubeUrl(url)) await _toolsManager.TryEnsureDenoAsync(cancellationToken).ConfigureAwait(false);
            try { await EnsureToolsAsync(cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException && !audioOnly &&
                formatId?.Contains('+') != true && !string.IsNullOrWhiteSpace(formatId))
            {
                // A single file that already has both tracks can be saved without FFmpeg.
                StatusChanged?.Invoke(this, "Continuing without FFmpeg.");
            }
        }

        if (!IsAvailable && !_skipToolProvisioning)
        {
            result.ErrorMessage = "yt-dlp is not available. Repair the tools in Settings.";
            result.ElapsedMilliseconds = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
            return result;
        }

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex)
            {
                result.ErrorMessage = $"Cannot create output directory: {ex.Message}";
                result.ElapsedMilliseconds = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
                return result;
            }
        }

        var targetDirectory = string.IsNullOrEmpty(directory) ? Environment.CurrentDirectory : directory!;
        if (!CheckDiskSpace(targetDirectory, minimumMB: 1024))
        {
            result.ErrorMessage = "Insufficient disk space (minimum 1GB required)";
            result.ElapsedMilliseconds = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
            return result;
        }

        var maxRetries = GetMaxRetryAttempts();
        var (initialBackoff, maxBackoff) = GetBackoffConfig();

        // Bound escalation to the rungs that are actually usable given our authentication.
        // Indexing Rungs directly would happily escalate into PO-token-gated clients that
        // we have no provider for, which can only ever 403 the media request.
        var candidates = Clients(url).ToList();
        if (candidates.Count == 0)
        {
            result.ErrorMessage = "No usable YouTube player client is available.";
            result.ElapsedMilliseconds = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
            return result;
        }

        var remembered = ClientRungCache.ContainsKey(CacheKeyFor(url))
            ? YouTubeClientLadder.Rungs[ResolveStartRung(url)].Id : "default";
        var rungIndex = Math.Max(0, candidates.FindIndex(r => r.Id == remembered));
        YtDlpFailure? lastFailure = null;
        var attempt = 0;

        while (attempt <= maxRetries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var rung = candidates[Math.Min(rungIndex, candidates.Count - 1)];
            var attemptResult = await DownloadOnceAsync(
                url, outputPath, formatId, maxHeight, audioOnly, rung, options, cancellationToken).ConfigureAwait(false);
            if (!attemptResult.Ok && DropUnreadableCookies(attemptResult.ExitCode, attemptResult.Stderr))
                attemptResult = await DownloadOnceAsync(
                    url, outputPath, formatId, maxHeight, audioOnly, rung, options, cancellationToken).ConfigureAwait(false);

            result.RetryAttempts = attempt;
            result.ToolExitCode = attemptResult.ExitCode;
            if (IsDiagnosticsEnabled())
                result.DetailedErrorInfo = attemptResult.Stderr.Length == 0
                    ? null
                    : string.Join('\n', attemptResult.Stderr);

            if (attemptResult.Ok)
            {
                if (!ValidateOutputFile(outputPath, out var actualPath, out var errorReason))
                {
                    result.ErrorMessage = errorReason;
                    result.OutputValidationFailed = true;
                    result.ElapsedMilliseconds = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
                    return result;
                }

                if (!audioOnly && options.ExpectAudio && ActiveFinalizer is { } finalizer)
                {
                    StatusChanged?.Invoke(this, "Checking the soundtrack...");
                    try
                    {
                        var check = await finalizer.EnsureAudioAsync(actualPath,
                            token => FetchAudioTrackAsync(url, actualPath, rung, options, token), cancellationToken).ConfigureAwait(false);
                        result.AudioMerged = check is AudioCheck.Recovered or AudioCheck.Converted;
                        if (check == AudioCheck.SourceIsSilent) result.Note = SilentNote;
                    }
                    catch (InvalidOperationException ex)
                    {
                        result.ErrorMessage = ex.Message;
                        result.OutputValidationFailed = true;
                        result.ElapsedMilliseconds = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
                        return result;
                    }
                }

                result.Success = true;
                result.OutputPath = actualPath;
                result.ActualOutputFile = actualPath;
                TrySetFileSize(result, actualPath);
                RememberRung(url, rung.Id);

                result.ElapsedMilliseconds = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
                StatusChanged?.Invoke(this, "Download completed!");
                return result;
            }

            lastFailure = YtDlpErrorClassifier.Classify(attemptResult.ExitCode, attemptResult.Stderr);
            result.FailureReason = lastFailure.Kind.ToString();

            if (lastFailure.ShouldEscalateClient && rungIndex < candidates.Count - 1)
            {
                rungIndex++;
                StatusChanged?.Invoke(this,
                    $"{lastFailure.Message} Trying the {candidates[rungIndex].Id} player client...");
                continue; // escalate immediately, without consuming a retry
            }

            if (!lastFailure.ShouldRetry)
                break;

            attempt++;
            if (attempt > maxRetries)
                break;

            var backoffSeconds = Math.Min(
                initialBackoff * (int)Math.Pow(2, attempt - 1),
                maxBackoff);

            StatusChanged?.Invoke(this,
                $"{lastFailure.Message} Retry {attempt}/{maxRetries} in {backoffSeconds}s...");

            await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), cancellationToken).ConfigureAwait(false);
        }

        result.ErrorMessage = lastFailure?.Message ?? "Download failed.";
        result.ElapsedMilliseconds = (long)(DateTime.UtcNow - startTime).TotalMilliseconds;
        DownloadFailed?.Invoke(this, lastFailure ?? YtDlpErrorClassifier.Describe(YtDlpFailureKind.Unknown));
        StatusChanged?.Invoke(this, result.ErrorMessage);
        return result;
    }

    private async Task<(bool Ok, string[] Stderr, int ExitCode)> DownloadOnceAsync(
        string url,
        string outputPath,
        string? formatId,
        int? maxHeight,
        bool audioOnly,
        YtDlpClientProfile rung,
        VideoOptions options,
        CancellationToken cancellationToken,
        bool keepContainer = false)
    {
        var settings = Settings;
        // The output path always carries an extension, so dots inside a title are safe here.
        var outputTemplate = Path.ChangeExtension(outputPath, null);

        var args = YtDlpArguments.Build(new YtDlpInvocation
        {
            Url = url,
            FormatSelector = BuildFormatSelector(formatId, audioOnly, IsFFmpegAvailable || _skipToolProvisioning),
            FormatSort = options.Sort ?? (maxHeight is { } height ? VideoQuality.Parse(height + "p").Sort : null),
            OutputPathWithoutExtension = outputTemplate,
            AudioOnly = audioOnly,
            AudioFormat = options.AudioFormat,
            KeepContainer = keepContainer,
            Referrer = options.Referrer,
            DenoPath = _toolsManager.IsDenoAvailable ? ToolsManager.DenoPath : null,
            PlayerClient = IsYouTubeUrl(url) && rung.Id != "default" ? rung.Id : null,
            FFmpegDirectory = IsFFmpegAvailable ? Path.GetDirectoryName(FFmpegPath) : null,
            CookieBrowser = _ignoreCookies ? null : settings.CookieBrowser,
            CookieProfile = settings.CookieProfile,
            AllowInsecureCertificates = settings.AllowInsecureCertificates,
            ConcurrentFragments = Math.Max(1, settings.SegmentsPerDownload),
            SocketTimeoutSeconds = 30
        });

        var directory = Path.GetDirectoryName(outputPath) ?? Environment.CurrentDirectory;

        // The limit covers silence, not total time. A long 4K download is healthy while it reports progress.
        var silence = TimeSpan.FromSeconds(GetDownloadTimeoutSeconds());
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchdog.CancelAfter(silence);

        try
        {
            var run = await _processRunner.RunAsync(
                new ProcessStartInfo
                {
                    FileName = YtDlpPath,
                    Arguments = args,
                    WorkingDirectory = directory
                },
                onStdOutLine: line => { watchdog.CancelAfter(silence); ParseProgressLine(line); },
                cancellationToken: watchdog.Token).ConfigureAwait(false);

            return (run.ExitCode == YtDlpExitCode.Success, run.StdErr.ToArray(), run.ExitCode);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (false, new[] { $"timed out: no progress for {silence.TotalMinutes:F0} minutes" }, YtDlpExitCode.GenericFailure);
        }
        catch (Exception ex)
        {
            return (false, new[] { ex.Message }, YtDlpExitCode.GenericFailure);
        }
    }

    /// <summary>Downloads the best audio track beside the video, or returns null when the source has none.</summary>
    private async Task<string?> FetchAudioTrackAsync(string url, string videoPath, YtDlpClientProfile rung,
        VideoOptions options, CancellationToken cancellationToken)
    {
        StatusChanged?.Invoke(this, "No sound found. Fetching the audio track...");
        var directory = Path.GetDirectoryName(Path.GetFullPath(videoPath))!;
        var name = "swiftgrab-audio-" + Guid.NewGuid().ToString("N");
        var run = await DownloadOnceAsync(url, Path.Combine(directory, name + ".tmp"), "ba", null, false, rung,
            options with { Sort = "acodec:aac" }, cancellationToken, keepContainer: true).ConfigureAwait(false);
        var files = Directory.GetFiles(directory, name + ".*");
        if (run.Ok && files.Length == 1) return files[0];

        foreach (var file in files) File.Delete(file);
        var failure = YtDlpErrorClassifier.Classify(run.ExitCode, run.Stderr);
        if (failure.Kind == YtDlpFailureKind.FormatUnavailable) return null;
        throw new InvalidOperationException("The video has no sound and its audio track could not be downloaded. " + failure.Message);
    }

    /// <summary>Continues without cookies when the browser's cookie store cannot be read.</summary>
    private bool DropUnreadableCookies(int exitCode, IEnumerable<string> stderr)
    {
        if (_ignoreCookies || !HasCookies ||
            YtDlpErrorClassifier.Classify(exitCode, stderr).Kind != YtDlpFailureKind.CookiesUnavailable) return false;
        _ignoreCookies = true;
        StatusChanged?.Invoke(this, "Browser cookies could not be read. Continuing without them...");
        return true;
    }

    // ---------------------------------------------------------------- ladder helpers

    private bool HasCookies => !_ignoreCookies && !string.IsNullOrWhiteSpace(Settings.CookieBrowser);

    private IEnumerable<YtDlpClientProfile> Clients(string url)
    {
        yield return new YtDlpClientProfile("default", false, false, "yt-dlp defaults");
        if (IsYouTubeUrl(url))
            foreach (var client in YouTubeClientLadder.Candidates(HasCookies)) yield return client;
    }

    private static int ResolveStartRung(string url)
    {
        var key = CacheKeyFor(url);
        return ClientRungCache.TryGetValue(key, out var cached) && YouTubeClientLadder.WorksWithoutPoToken(cached)
            ? cached
            : 0;
    }

    private static void RememberRung(string url, string rungId)
    {
        if (rungId == "default")
        {
            ClientRungCache.TryRemove(CacheKeyFor(url), out _);
            return;
        }
        var index = YouTubeClientLadder.Rungs
            .Select((r, i) => (r, i))
            .FirstOrDefault(t => t.r.Id == rungId).i;

        ClientRungCache[CacheKeyFor(url)] = index;
        ClientRungCache[GlobalCacheKey] = index;
    }

    private static string CacheKeyFor(string url) =>
        TryExtractYouTubeId(url) ?? GlobalCacheKey;

    private static string? TryExtractYouTubeId(string url)
    {
        var match = Regex.Match(url, @"(?:v=|youtu\.be/|/shorts/|/embed/)([A-Za-z0-9_-]{11})");
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Clears the cached client rungs. Used by tests and by a manual refresh.</summary>
    public static void ClearClientRungCache() => ClientRungCache.Clear();

    // ---------------------------------------------------------------- parsing

    private VideoInfo? ParseInfoJson(string url, string[] stdout)
    {
        if (stdout.Length == 0)
            return null;

        // --dump-json emits one JSON document per line; we pass --no-playlist so there is one.
        var line = stdout.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
        if (line is null)
            return null;

        try
        {
            using var doc = JsonDocument.Parse(line);
            return ParseInfo(doc.RootElement.Clone(), url);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private VideoInfo ParseInfo(JsonElement root, string url)
    {
        var info = new VideoInfo { PageUrl = url };

        info.Id = GetJsonString(root, "id") ?? "";
        info.Title = GetJsonString(root, "title") ?? "Unknown";
        info.Description = GetJsonString(root, "description");
        info.Author = GetJsonString(root, "uploader") ?? GetJsonString(root, "channel");
        info.ThumbnailUrl = GetJsonString(root, "thumbnail");
        info.Platform = GetJsonString(root, "extractor_key")?.ToLowerInvariant() ?? "generic";

        if (root.TryGetProperty("duration", out var duration) && duration.ValueKind == JsonValueKind.Number)
            info.DurationSeconds = duration.GetDouble();

        if (root.TryGetProperty("view_count", out var viewCount) && viewCount.ValueKind == JsonValueKind.Number)
            info.ViewCount = viewCount.GetInt64();

        if (root.TryGetProperty("is_live", out var isLive) && isLive.ValueKind == JsonValueKind.True)
            info.IsLive = true;

        if (root.TryGetProperty("formats", out var formats) && formats.ValueKind == JsonValueKind.Array)
        {
            foreach (var formatJson in formats.EnumerateArray())
            {
                var format = ParseFormat(formatJson);
                if (format is null || string.IsNullOrEmpty(format.Url))
                    continue;

                // Generic direct media often omits codecs. Keep these formats selectable.
                if (!format.HasAudio && !format.HasVideo &&
                    GetJsonString(formatJson, "vcodec") == null && GetJsonString(formatJson, "acodec") == null &&
                    format.Extension is "mp4" or "webm" or "mkv" or "mov")
                {
                    format.VideoCodec = "unknown";
                    format.AudioCodec = "unknown";
                }
                if (!format.HasVideo && !format.HasAudio) continue;
                // yt-dlp writes "none" for a missing track and leaves the codec out when it does not know.
                // Treating unknown as silent hid HLS formats that do have sound.
                if (format.HasVideo && !format.HasAudio && GetJsonString(formatJson, "acodec") == null)
                    format.AudioCodec = "unknown";
                info.Formats.Add(format);

                if (format.IsCombined)
                    info.CombinedFormats.Add(format);
                else if (format.IsVideoOnly)
                    info.VideoOnlyFormats.Add(format);
                else if (format.IsAudioOnly)
                    info.AudioFormats.Add(format);
            }
        }

        info.Formats = info.Formats.OrderByDescending(f => f.Height ?? 0)
            .ThenByDescending(f => f.Bitrate ?? 0).ToList();
        info.CombinedFormats = info.CombinedFormats.OrderByDescending(f => f.Height ?? 0)
            .ThenByDescending(f => f.Bitrate ?? 0).ToList();
        info.VideoOnlyFormats = info.VideoOnlyFormats.OrderByDescending(f => f.Height ?? 0)
            .ThenByDescending(f => f.Bitrate ?? 0).ToList();
        info.AudioFormats = info.AudioFormats.OrderByDescending(f => f.AudioBitrate ?? f.Bitrate ?? 0).ToList();

        return info;
    }

    private VideoFormat? ParseFormat(JsonElement formatJson)
    {
        try
        {
            var format = new VideoFormat
            {
                FormatId = GetJsonString(formatJson, "format_id") ?? "",
                Url = GetJsonString(formatJson, "url") ?? "",
                Extension = GetJsonString(formatJson, "ext") ?? "mp4",
                VideoCodec = GetJsonString(formatJson, "vcodec"),
                AudioCodec = GetJsonString(formatJson, "acodec")
            };
            format.Container = GetJsonString(formatJson, "container") ?? format.Extension;

            if (formatJson.TryGetProperty("width", out var width) && width.ValueKind == JsonValueKind.Number)
                format.Width = width.GetInt32();
            if (formatJson.TryGetProperty("height", out var height) && height.ValueKind == JsonValueKind.Number)
                format.Height = (int)height.GetDouble();
            if (formatJson.TryGetProperty("fps", out var fps) && fps.ValueKind == JsonValueKind.Number)
                format.Fps = fps.GetDouble();

            if (formatJson.TryGetProperty("tbr", out var tbr) && tbr.ValueKind == JsonValueKind.Number)
                format.Bitrate = (long)(tbr.GetDouble() * 1000);
            else if (formatJson.TryGetProperty("vbr", out var vbr) && vbr.ValueKind == JsonValueKind.Number)
                format.VideoBitrate = (long)(vbr.GetDouble() * 1000);

            if (formatJson.TryGetProperty("abr", out var abr) && abr.ValueKind == JsonValueKind.Number)
                format.AudioBitrate = (long)(abr.GetDouble() * 1000);

            if (formatJson.TryGetProperty("filesize", out var filesize) && filesize.ValueKind == JsonValueKind.Number)
                format.FileSize = filesize.GetInt64();
            else if (formatJson.TryGetProperty("filesize_approx", out var approx) && approx.ValueKind == JsonValueKind.Number)
                format.FileSize = (long)approx.GetDouble();

            if (formatJson.TryGetProperty("asr", out var asr) && asr.ValueKind == JsonValueKind.Number)
                format.AudioSampleRate = asr.GetInt32();

            if (format.AudioCodec == "none") format.AudioCodec = null;
            if (format.VideoCodec == "none") format.VideoCodec = null;

            return format;
        }
        catch
        {
            return null;
        }
    }

    private static string? GetJsonString(JsonElement element, string property)
    {
        if (element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String)
            return value.GetString();
        return null;
    }

    // ---------------------------------------------------------------- progress

    private void ParseProgressLine(string line)
    {
        var match = ProgressRegex.Match(line);
        if (match.Success)
        {
            var percentage = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var totalSize = double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            var sizeUnit = match.Groups[3].Value;

            var totalBytes = ConvertToBytes(totalSize, sizeUnit);
            var downloadedBytes = totalBytes > 0 ? (long)(totalBytes * percentage / 100.0) : 0;

            var speedText = match.Groups[4].Success ? match.Groups[4].Value.Trim() : string.Empty;
            var etaText = match.Groups[5].Success ? match.Groups[5].Value.Trim() : string.Empty;

            if (speedText.Contains("Unknown", StringComparison.OrdinalIgnoreCase))
                speedText = "calculating...";
            if (etaText.Contains("Unknown", StringComparison.OrdinalIgnoreCase))
                etaText = string.Empty;

            var progress = new VideoDownloadProgress
            {
                Percentage = percentage,
                TotalBytes = totalBytes,
                DownloadedBytes = downloadedBytes,
                TotalSizeText = $"{match.Groups[2].Value} {sizeUnit}",
                SpeedText = speedText,
                EtaText = etaText
            };

            ProgressChanged?.Invoke(this, progress);
            return;
        }

        if (line.Contains("[Merger]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Merging", StringComparison.OrdinalIgnoreCase))
        {
            StatusChanged?.Invoke(this, "Merging video and audio...");
        }
        else if (line.Contains("[ExtractAudio]", StringComparison.OrdinalIgnoreCase))
        {
            StatusChanged?.Invoke(this, "Extracting audio...");
        }
    }

    private static long ConvertToBytes(double size, string unit) =>
        unit.ToUpperInvariant() switch
        {
            "GIB" or "GB" => (long)(size * 1024 * 1024 * 1024),
            "MIB" or "MB" => (long)(size * 1024 * 1024),
            "KIB" or "KB" => (long)(size * 1024),
            _ => (long)size
        };

    private static string BuildFormatSelector(string? formatId, bool audioOnly, bool ffmpegAvailable)
    {
        if (!string.IsNullOrEmpty(formatId))
            return formatId;

        if (audioOnly)
            return "ba/b";

        // Without FFmpeg only a single file that already has both tracks can be used.
        return ffmpegAvailable ? VideoQuality.WithAudio : "b";
    }

    private bool ValidateOutputFile(string expectedPath, out string actualPath, out string? errorReason)
    {
        actualPath = FindOutputFile(expectedPath);

        if (!File.Exists(actualPath))
        {
            errorReason = "Download completed but the output file was not found.";
            return false;
        }

        if (new FileInfo(actualPath).Length == 0)
        {
            errorReason = "The downloaded file is empty (0 bytes).";
            return false;
        }

        try { MediaGuard.Validate(actualPath); }
        catch (Engines.WebPageException error)
        {
            errorReason = error.Message;
            return false;
        }
        errorReason = null;
        return true;
    }

    private static string FindOutputFile(string templatePath)
    {
        var directory = Path.GetDirectoryName(templatePath) ?? ".";
        var baseName = Path.GetFileNameWithoutExtension(templatePath);

        if (File.Exists(templatePath)) return templatePath;
        foreach (var ext in new[] { ".mp4", ".mkv", ".webm", ".m4a", ".mp3", ".opus", ".mov", ".aac", ".ogg" })
        {
            var path = Path.Combine(directory, baseName + ext);
            if (File.Exists(path))
                return path;
        }

        return templatePath;
    }

    private static void TrySetFileSize(VideoDownloadResult result, string path)
    {
        try
        {
            if (File.Exists(path))
                result.FileSizeBytes = new FileInfo(path).Length;
        }
        catch
        {
            // Size is cosmetic; never fail a successful download over it.
        }
    }

    private static bool CheckDiskSpace(string directory, int minimumMB)
    {
        try
        {
            var driveInfo = new DriveInfo(Path.GetPathRoot(directory) ?? "C:\\");
            return driveInfo.AvailableFreeSpace > minimumMB * 1024L * 1024L;
        }
        catch
        {
            return true;
        }
    }

    private static bool IsYouTubeUrl(string url) =>
        url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase);
}
