using System;
using System.Collections.Generic;
using System.Linq;

namespace SwiftGrab.Services.VideoDownload;

/// <summary>
/// Classification of a yt-dlp failure. Ordered roughly from "retry may help" to
/// "this will never succeed".
/// </summary>
public enum YtDlpFailureKind
{
    /// <summary>Process succeeded (exit code 0).</summary>
    None = 0,

    /// <summary>yt-dlp exited non-zero and stderr could not be attributed.</summary>
    Unknown,

    /// <summary>Transient network problem - retrying is reasonable.</summary>
    NetworkTransient,

    /// <summary>Server-side throttling (HTTP 429). Retry after a longer delay.</summary>
    RateLimited,

    /// <summary>YouTube demanded proof the client is not a bot.</summary>
    BotCheck,

    /// <summary>
    /// Formats were listed but the stream fetch was refused for want of a PO token.
    /// Retrying identically will fail again; escalate the client ladder.
    /// </summary>
    PoTokenRequired,

    /// <summary>Video exists but requires an authenticated (age-restricted) session.</summary>
    AuthenticationRequired,

    /// <summary>Video is private.</summary>
    PrivateVideo,

    /// <summary>Video removed, deleted or otherwise unavailable.</summary>
    UnavailableVideo,

    /// <summary>Blocked in the viewer's region.</summary>
    GeoBlocked,

    /// <summary>Live stream has ended.</summary>
    LiveEnded,

    /// <summary>No format matched the requested selector.</summary>
    FormatUnavailable,

    /// <summary>Format exists but is DRM-protected (no unencrypted stream offered).</summary>
    DrmProtected,

    /// <summary>FFmpeg post-processing (merge/remux) failed.</summary>
    MergeFailed,

    /// <summary>Disk full or write failed.</summary>
    DiskFull,

    /// <summary>The yt-dlp binary itself is missing or will not start.</summary>
    ToolUnavailable,

    /// <summary>We built an argument string yt-dlp rejected - a bug in SwiftGrab.</summary>
    InvalidArguments,

    /// <summary>Operation was cancelled by the user.</summary>
    Cancelled,

    /// <summary>The selected browser's cookies could not be read. The request itself was never made.</summary>
    CookiesUnavailable
}

/// <summary>
/// Outcome of classifying a failed yt-dlp run.
/// </summary>
/// <param name="Kind">The failure category.</param>
/// <param name="Message">User-facing explanation.</param>
/// <param name="ShouldRetry">Whether an identical retry could plausibly succeed.</param>
/// <param name="ShouldEscalateClient">Whether the client ladder should advance a rung.</param>
public sealed record YtDlpFailure(YtDlpFailureKind Kind, string Message, bool ShouldRetry, bool ShouldEscalateClient)
{
    /// <summary>A non-failure sentinel.</summary>
    public static readonly YtDlpFailure Success =
        new(YtDlpFailureKind.None, string.Empty, false, false);
}

/// <summary>
/// Maps a yt-dlp exit code plus stderr onto a <see cref="YtDlpFailure"/>.
/// Pure and side-effect free.
/// </summary>
public static class YtDlpErrorClassifier
{
    // Order matters: the first matching pattern wins, so specific patterns precede general ones.
    private static readonly (YtDlpFailureKind Kind, string[] Needles)[] Rules =
    {
        // Current Chrome and Edge lock and encrypt their cookie store on Windows.
        (YtDlpFailureKind.CookiesUnavailable, new[]
        {
            "cookie database", "cookies database", "Failed to decrypt with DPAPI", "failed to load cookies",
            "Failed to decrypt cookie"
        }),
        (YtDlpFailureKind.PrivateVideo, new[]
        {
            "Private video", "This video is private", "Sign in if you've been granted access"
        }),

        // BotCheck MUST precede AuthenticationRequired: both share the
        // "Sign in to confirm..." prefix and only the trailing clause distinguishes them.
        (YtDlpFailureKind.BotCheck, new[]
        {
            "Sign in to confirm you're not a bot", "confirm you're not a bot",
            "not a bot", "bot detection"
        }),

        // FormatUnavailable MUST precede UnavailableVideo: "Requested format is not
        // available" also contains the substring "not available".
        (YtDlpFailureKind.FormatUnavailable, new[]
        {
            "Requested format is not available", "Requested format not available",
            "No video formats found", "format is not available"
        }),

        (YtDlpFailureKind.AuthenticationRequired, new[]
        {
            "Sign in to confirm your age", "age-restricted", "age restricted",
            "This video may be inappropriate", "requires authentication",
            "Login required", "members-only", "join this channel"
        }),

        // Deliberately does NOT include the bare substring "not available" - it is too
        // greedy and swallows format-selection and geo-block messages.
        (YtDlpFailureKind.UnavailableVideo, new[]
        {
            "Video unavailable", "This video is unavailable", "Video has been removed",
            "This video has been removed", "account associated with this video has been terminated",
            "does not exist"
        }),
        (YtDlpFailureKind.GeoBlocked, new[]
        {
            "not available in your country", "Blocked it in your country",
            "uploader has not made this video available", "geo restricted", "geo-restricted"
        }),
        (YtDlpFailureKind.LiveEnded, new[]
        {
            "This live event will begin", "live event has ended", "Premieres in"
        }),
        (YtDlpFailureKind.PoTokenRequired, new[]
        {
            "PO Token", "po_token", "proof of origin", "nsig extraction failed",
            "Failed to extract n function", "unable to extract nsig", "n challenge"
        }),
        (YtDlpFailureKind.DrmProtected, new[]
        {
            "DRM protected", "drm"
        }),
        (YtDlpFailureKind.MergeFailed, new[]
        {
            "Unable to merge formats", "ffmpeg exited with code", "postprocessing:",
            "Postprocessing:", "[Merger]", "ffprobe", "Error merging"
        }),
        (YtDlpFailureKind.ToolUnavailable, new[]
        {
            "ffmpeg is not installed", "ffmpeg not found",
            "You have not declared ffmpeg", "Unable to run program \"ffmpeg",
            "ffprobe", "yt-dlp is not installed"
        }),
        (YtDlpFailureKind.DiskFull, new[]
        {
            "No space left on device", "No space left", "disk full", "Permission denied"
        }),
        (YtDlpFailureKind.RateLimited, new[]
        {
            "HTTP Error 429", "Too Many Requests", "rate limit", "429 Client Error"
        }),
        (YtDlpFailureKind.NetworkTransient, new[]
        {
            "timed out", "timeout", "Connection reset", "Connection refused",
            "Connection aborted", "Read timed out", "Remote end closed connection",
            "HTTP Error 5", "Unable to connect", "Network is unreachable",
            "temporarily unavailable", "IncompleteRead", "Incomplete data received",
            "Max retries exceeded"
        }),
        (YtDlpFailureKind.Cancelled, new[]
        {
            "Interrupted by user", "cancelled by user"
        })
    };

    /// <summary>
    /// Classifies a failed run.
    /// </summary>
    /// <param name="exitCode">Process exit code.</param>
    /// <param name="stderr">Captured stderr lines, may be empty.</param>
    public static YtDlpFailure Classify(int exitCode, IEnumerable<string>? stderr)
    {
        var text = string.Join("\n", stderr ?? Enumerable.Empty<string>());

        // Exit codes carry almost no information on their own except for these, so they
        // are checked before the stderr text.
        switch (exitCode)
        {
            case YtDlpExitCode.Success:
                return YtDlpFailure.Success;

            case YtDlpExitCode.InvalidArguments:
                // yt-dlp rejected our argv - a SwiftGrab bug, not a user/content problem.
                return new YtDlpFailure(
                    YtDlpFailureKind.InvalidArguments,
                    "yt-dlp rejected the arguments SwiftGrab generated. This is an internal error.",
                    ShouldRetry: false,
                    ShouldEscalateClient: false);

            case YtDlpExitCode.Cancelled:
                return new YtDlpFailure(
                    YtDlpFailureKind.Cancelled,
                    "Download cancelled.",
                    ShouldRetry: false,
                    ShouldEscalateClient: false);

            case YtDlpExitCode.UpdaterFailure:
                return new YtDlpFailure(
                    YtDlpFailureKind.ToolUnavailable,
                    "The yt-dlp updater crashed.",
                    ShouldRetry: false,
                    ShouldEscalateClient: false);
        }

        if (!string.IsNullOrWhiteSpace(text))
        {
            foreach (var (kind, needles) in Rules)
            {
                foreach (var needle in needles)
                {
                    if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        return Describe(kind, text);
                    }
                }
            }
        }

        // Exit code 1 with unrecognised stderr: yt-dlp's generic failure. Treating it as
        // transient by default is what previously caused private/deleted videos to burn
        // every retry with backoff, so unknown is explicitly non-retryable.
        return new YtDlpFailure(
            YtDlpFailureKind.Unknown,
            FirstMeaningfulLine(text) ?? "yt-dlp failed for an unknown reason.",
            ShouldRetry: false,
            ShouldEscalateClient: true);
    }

    /// <summary>
    /// Produces the user-facing message and retry/escalation policy for a failure kind.
    /// </summary>
    public static YtDlpFailure Describe(YtDlpFailureKind kind, string stderr = "")
    {
        var (message, retry, escalate) = kind switch
        {
            YtDlpFailureKind.PrivateVideo =>
                ("This video is private.", false, true),
            YtDlpFailureKind.AuthenticationRequired =>
                ("This video needs a signed-in session. Choose a browser for cookies in Settings, then retry.", false, true),
            YtDlpFailureKind.BotCheck =>
                ("YouTube asked us to prove we are not a bot. This is usually rate limiting - wait a few minutes and retry.", true, true),
            YtDlpFailureKind.UnavailableVideo =>
                ("This video is unavailable or has been removed.", false, true),
            YtDlpFailureKind.GeoBlocked =>
                ("This video is blocked in your region.", false, true),
            YtDlpFailureKind.LiveEnded =>
                ("This live stream has ended.", false, false),
            YtDlpFailureKind.PoTokenRequired =>
                ("YouTube refused the stream request for lack of a PO token. Trying a different player client.", false, true),
            YtDlpFailureKind.DrmProtected =>
                ("Only DRM-protected formats are offered for this video, so it cannot be downloaded.", false, false),
            YtDlpFailureKind.FormatUnavailable =>
                ("No format matched the requested quality. Try a different resolution.", false, true),
            YtDlpFailureKind.MergeFailed =>
                ("FFmpeg failed to merge the audio and video streams. Try repairing the tools in Settings.", false, false),
            YtDlpFailureKind.ToolUnavailable =>
                ("yt-dlp or FFmpeg is missing or not working. Repair the tools in Settings.", false, false),
            YtDlpFailureKind.DiskFull =>
                ("There is not enough free disk space.", false, false),
            YtDlpFailureKind.RateLimited =>
                ("YouTube is rate limiting us. Waiting before retrying.", true, false),
            YtDlpFailureKind.NetworkTransient =>
                ("A network error interrupted the download.", true, false),
            YtDlpFailureKind.Cancelled =>
                ("Download cancelled.", false, false),
            YtDlpFailureKind.CookiesUnavailable =>
                ("The browser cookies chosen in Settings could not be read. Close that browser or choose Firefox.", false, false),
            YtDlpFailureKind.InvalidArguments =>
                ("yt-dlp rejected the arguments SwiftGrab generated. This is an internal error.", false, false),
            _ =>
                (FirstMeaningfulLine(stderr) ?? "yt-dlp failed for an unknown reason.", false, true)
        };

        return new YtDlpFailure(kind, message, retry, escalate);
    }

    private static string? FirstMeaningfulLine(string text)
    {
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l =>
                l.Length > 0 &&
                !l.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase) &&
                !l.StartsWith("[debug]", StringComparison.OrdinalIgnoreCase));
    }
}