using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SwiftGrab.Services.VideoDownload;

/// <summary>
/// Inputs that shape a yt-dlp invocation. Deliberately a plain data carrier so the
/// builder stays a pure function and can be asserted on without touching the filesystem
/// or spawning a process.
/// </summary>
public sealed record YtDlpInvocation
{
    /// <summary>Target URL.</summary>
    public required string Url { get; init; }

    /// <summary>yt-dlp format selector, e.g. <c>bestvideo+bestaudio/best</c>.</summary>
    public required string FormatSelector { get; init; }

    /// <summary>
    /// Output path WITHOUT extension. yt-dlp appends the real container via <c>%(ext)s</c>.
    /// </summary>
    public required string OutputPathWithoutExtension { get; init; }
    public bool AudioOnly { get; init; }

    /// <summary>Container for audio-only downloads: mp3 or m4a.</summary>
    public string AudioFormat { get; init; } = "mp3";

    /// <summary>yt-dlp <c>-S</c> preference list, or null for yt-dlp's own order.</summary>
    public string? FormatSort { get; init; }

    /// <summary>Keep the stream exactly as delivered instead of producing an MP4.</summary>
    public bool KeepContainer { get; init; }

    /// <summary>Bundled Deno executable. YouTube hides most formats when no JavaScript runtime is available.</summary>
    public string? DenoPath { get; init; }

    /// <summary>Page that linked to the media. Some hosts refuse requests without it.</summary>
    public string? Referrer { get; init; }

    /// <summary>
    /// Innertube client list for <c>--extractor-args youtube:player_client=...</c>, or null
    /// for non-YouTube sites where the argument is meaningless.
    /// </summary>
    public string? PlayerClient { get; init; }

    /// <summary>Directory containing ffmpeg.exe, or null when FFmpeg is unavailable.</summary>
    public string? FFmpegDirectory { get; init; }

    /// <summary>Browser name for <c>--cookies-from-browser</c>, or null for none.</summary>
    public string? CookieBrowser { get; init; }

    /// <summary>Optional browser profile for <c>--cookies-from-browser</c>.</summary>
    public string? CookieProfile { get; init; }

    /// <summary>
    /// Escape hatch for TLS-intercepting corporate proxies. Off by default: this disables
    /// certificate validation for the whole run and makes tool/media fetches MitM-able.
    /// </summary>
    public bool AllowInsecureCertificates { get; init; }

    /// <summary>Concurrent fragment downloads for DASH/HLS streams.</summary>
    public int ConcurrentFragments { get; init; } = 1;

    /// <summary>Per-socket inactivity timeout, seconds.</summary>
    public int SocketTimeoutSeconds { get; init; } = 30;

    /// <summary>Whether to allow playlist expansion.</summary>
    public bool AllowPlaylist { get; init; }
}

/// <summary>
/// Builds the yt-dlp argument string. Pure: no I/O, no process, no settings access.
/// </summary>
public static class YtDlpArguments
{
    /// <summary>
    /// Builds the full argument string.
    /// </summary>
    /// <remarks>
    /// Note on retry: yt-dlp's own --retries/--fragment-retries are deliberately NOT set.
    /// Previously both were 10 while the caller also looped 4 times, yielding up to 44
    /// attempts on a permanently broken URL. Retry policy now lives solely in the caller's
    /// backoff loop, which can classify the failure before deciding to try again.
    /// </remarks>
    public static string Build(YtDlpInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        if (string.IsNullOrWhiteSpace(invocation.Url))
            throw new ArgumentException("Url is required.", nameof(invocation));
        if (string.IsNullOrWhiteSpace(invocation.FormatSelector))
            throw new ArgumentException("FormatSelector is required.", nameof(invocation));

        var args = new List<string>
        {
            "-f", Quote(invocation.FormatSelector),
            "-o", Quote(invocation.OutputPathWithoutExtension.Replace("%", "%%") + ".%(ext)s"),
            "--newline",
            "--progress",
            "--no-color",
            "--no-warnings",
            "--encoding", "utf-8"
        };

        if (!string.IsNullOrWhiteSpace(invocation.FormatSort))
            args.AddRange(["-S", Quote(invocation.FormatSort)]);

        AddCommon(args, invocation);

        if (!string.IsNullOrWhiteSpace(invocation.PlayerClient))
        {
            args.Add("--extractor-args");
            args.Add(Quote($"youtube:player_client={invocation.PlayerClient}"));
        }

        if (!string.IsNullOrWhiteSpace(invocation.FFmpegDirectory))
        {
            args.Add("--ffmpeg-location");
            args.Add(Quote(invocation.FFmpegDirectory!));

            if (invocation.AudioOnly)
            {
                args.AddRange(new[] { "--extract-audio", "--audio-format", invocation.AudioFormat == "m4a" ? "m4a" : "mp3" });
                // yt-dlp's default MP3 setting is medium quality.
                args.AddRange(new[] { "--audio-quality", "0" });
            }
            else if (!invocation.KeepContainer)
            {
                args.AddRange(new[] { "--merge-output-format", "mp4", "--remux-video", "mp4" });
            }
        }

        if (invocation.ConcurrentFragments > 1)
        {
            args.Add("--concurrent-fragments");
            args.Add(invocation.ConcurrentFragments.ToString(CultureInfo.InvariantCulture));
        }

        if (invocation.SocketTimeoutSeconds > 0)
        {
            args.Add("--socket-timeout");
            args.Add(invocation.SocketTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        }

        var cookies = BuildCookieArg(invocation);
        if (cookies is not null)
        {
            args.Add("--cookies-from-browser");
            args.Add(Quote(cookies));
        }

        // Explicit opt-in only. Never the default.
        if (invocation.AllowInsecureCertificates)
            args.Add("--no-check-certificates");

        args.Add("--");
        args.Add(Quote(invocation.Url));
        return string.Join(' ', args);
    }

    /// <summary>
    /// Builds the argument string for a metadata-only extraction (<c>--dump-json</c>).
    /// No format selector and no output template are emitted.
    /// </summary>
    public static string BuildForExtraction(YtDlpInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        if (string.IsNullOrWhiteSpace(invocation.Url))
            throw new ArgumentException("Url is required.", nameof(invocation));

        var args = new List<string> { "--dump-json", "--no-color", "--no-warnings", "--encoding", "utf-8" };

        AddCommon(args, invocation);

        if (!string.IsNullOrWhiteSpace(invocation.PlayerClient))
        {
            args.Add("--extractor-args");
            args.Add(Quote($"youtube:player_client={invocation.PlayerClient}"));
        }

        if (!string.IsNullOrWhiteSpace(invocation.FFmpegDirectory))
        {
            args.Add("--ffmpeg-location");
            args.Add(Quote(invocation.FFmpegDirectory!));
        }

        var cookies = BuildCookieArg(invocation);
        if (cookies is not null)
        {
            args.Add("--cookies-from-browser");
            args.Add(Quote(cookies));
        }

        if (invocation.AllowInsecureCertificates)
            args.Add("--no-check-certificates");

        args.Add("--");
        args.Add(Quote(invocation.Url));
        return string.Join(' ', args);
    }

    private static void AddCommon(List<string> args, YtDlpInvocation invocation)
    {
        args.AddRange(["--ignore-config", "--js-runtimes", "node"]);
        if (!string.IsNullOrWhiteSpace(invocation.DenoPath))
            args.AddRange(["--js-runtimes", Quote("deno:" + invocation.DenoPath)]);
        if (!invocation.AllowPlaylist)
            args.Add("--no-playlist");
        if (!string.IsNullOrWhiteSpace(invocation.Referrer))
            args.AddRange(["--referer", Quote(invocation.Referrer)]);
    }

    /// <summary>
    /// Builds the <c>--cookies-from-browser</c> value: <c>browser</c> or <c>browser:profile</c>.
    /// Returns null when no browser is configured.
    /// </summary>
    public static string? BuildCookieArg(YtDlpInvocation invocation)
    {
        if (string.IsNullOrWhiteSpace(invocation.CookieBrowser))
            return null;

        var browser = invocation.CookieBrowser!.Trim().ToLowerInvariant();
        if (!IsSupportedBrowser(browser))
            return null;

        if (string.IsNullOrWhiteSpace(invocation.CookieProfile))
            return browser;

        return $"{browser}:{invocation.CookieProfile!.Trim()}";
    }

    /// <summary>
    /// Browsers yt-dlp's <c>--cookies-from-browser</c> accepts.
    /// </summary>
    public static bool IsSupportedBrowser(string? browser)
    {
        if (string.IsNullOrWhiteSpace(browser))
            return false;

        return browser.Trim().ToLowerInvariant() switch
        {
            "brave" or "chrome" or "chromium" or "edge" or "firefox"
                or "opera" or "safari" or "vivaldi" or "whale" => true,
            _ => false
        };
    }

    /// <summary>
    /// Quotes an argument for Windows CreateProcess parsing.
    /// </summary>
    /// <remarks>
    /// yt-dlp URLs and output templates can contain spaces, ampersands and parentheses.
    /// A raw interpolated string is not safe here; note the deliberate handling of the
    /// trailing backslash, which would otherwise escape the closing quote.
    /// </remarks>
    public static string Quote(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "\"\"";

        var needsQuotes = value.Any(c => char.IsWhiteSpace(c) || c is '"' or '&' or '(' or ')' or '^' or '|');
        if (!needsQuotes)
            return value;

        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var backslashes = 0;
            while (i < value.Length && value[i] == '\\')
            {
                backslashes++;
                i++;
            }

            if (i == value.Length)
            {
                // Trailing backslashes must be doubled or they escape the closing quote.
                sb.Append('\\', backslashes * 2);
                break;
            }

            if (value[i] == '"')
                sb.Append('\\', backslashes * 2 + 1);
            else
                sb.Append('\\', backslashes);

            sb.Append(value[i]);
        }

        sb.Append('"');
        return sb.ToString();
    }
}
