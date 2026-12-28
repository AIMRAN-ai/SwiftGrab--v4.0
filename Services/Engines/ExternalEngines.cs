using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SwiftGrab.Services.Engines;

/// <summary>What an external tool needs to fetch one HTTP resource.</summary>
public sealed record TransferRequest(string Url, string Output)
{
    public string? Referrer { get; init; }
    public string? UserAgent { get; init; }
    public NetworkCredential? Credentials { get; init; }
    public int Connections { get; init; } = 8;
    public int SpeedLimitKBps { get; init; }
}

public readonly record struct TransferProgress(long Downloaded, long Total, int Peers = 0);

/// <summary>
/// Backup engines that run as separate processes: aria2 (HTTP and BitTorrent), the curl that
/// ships with Windows, and FFmpeg for HLS/DASH streams. Each returns only on success.
/// </summary>
public sealed class ExternalEngines
{
    private readonly IProcessRunner _runner;
    private readonly Func<string> _aria2;
    private readonly Func<string> _curl;
    private readonly Func<string> _ffmpeg;

    public ExternalEngines(IProcessRunner runner) : this(runner, () => ToolsManager.Aria2Path,
        () => Path.Combine(Environment.SystemDirectory, "curl.exe"), () => ToolsManager.FFmpegPath) { }

    internal ExternalEngines(IProcessRunner runner, Func<string> aria2, Func<string> curl, Func<string> ffmpeg)
    {
        _runner = runner;
        _aria2 = aria2;
        _curl = curl;
        _ffmpeg = ffmpeg;
    }

    public bool HasAria2 => File.Exists(_aria2());
    public bool HasCurl => File.Exists(_curl());
    public bool HasFFmpeg => File.Exists(_ffmpeg());

    // ------------------------------------------------------------------ HTTP

    public async Task Aria2HttpAsync(TransferRequest request, Action<TransferProgress> progress, CancellationToken token)
    {
        // The URL and credentials go through a private file. Command lines are visible to other processes.
        var job = await WriteJobFileAsync(BuildAria2Job(request), token).ConfigureAwait(false);
        try
        {
            var connections = Math.Clamp(request.Connections, 1, 16);
            var start = NewProcess(_aria2(), Aria2Common(request.SpeedLimitKBps));
            foreach (var arg in new[]
            {
                "--input-file=" + job, "--continue=true", "--allow-overwrite=true", "--auto-file-renaming=false",
                $"--max-connection-per-server={connections}", $"--split={connections}", "--min-split-size=1M",
                "--max-tries=4", "--retry-wait=3", "--connect-timeout=30", "--timeout=60"
            }) start.ArgumentList.Add(arg);
            await RunAsync(start, "aria2", line => Report(line, progress), token).ConfigureAwait(false);
        }
        finally { TryDelete(job); }
    }

    internal static string BuildAria2Job(TransferRequest request)
    {
        var text = new StringBuilder().Append(CleanUrl(request.Url)).Append('\n');
        void Option(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) text.Append(' ').Append(name).Append('=').Append(OneLine(value)).Append('\n');
        }
        Option("dir", Path.GetDirectoryName(Path.GetFullPath(request.Output)));
        Option("out", Path.GetFileName(request.Output));
        Option("referer", request.Referrer is { } referrer ? CleanUrl(referrer) : null);
        Option("user-agent", request.UserAgent);
        Option("http-user", request.Credentials?.UserName);
        Option("http-passwd", request.Credentials?.Password);
        return text.ToString();
    }

    public async Task CurlAsync(TransferRequest request, Action<TransferProgress> progress, CancellationToken token)
    {
        var job = await WriteJobFileAsync(BuildCurlConfig(request), token).ConfigureAwait(false);
        using var polling = CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher = WatchSizeAsync(request.Output, progress, polling.Token);
        try
        {
            // --disable must come first: it stops curl from reading the user's own configuration.
            var start = NewProcess(_curl(), ["--disable", "--config", job]);
            await RunAsync(start, "curl", null, token).ConfigureAwait(false);
        }
        finally
        {
            polling.Cancel();
            await watcher.ConfigureAwait(false);
            TryDelete(job);
        }
    }

    internal static string BuildCurlConfig(TransferRequest request)
    {
        var text = new StringBuilder("location\nfail\nsilent\nshow-error\n" +
            "proto = \"=http,https\"\nproto-redir = \"=http,https\"\n" +
            "retry = 3\nretry-delay = 3\nconnect-timeout = 30\nspeed-limit = 1\nspeed-time = 60\n");
        void Option(string name, string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            text.Append(name).Append(" = \"")
                .Append(OneLine(value).Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\"\n");
        }
        Option("url", CleanUrl(request.Url));
        Option("output", Path.GetFullPath(request.Output));
        Option("referer", request.Referrer is { } referrer ? CleanUrl(referrer) : null);
        Option("user-agent", request.UserAgent);
        if (request.Credentials is { } login) Option("user", login.UserName + ":" + login.Password);
        if (request.SpeedLimitKBps > 0) Option("limit-rate", request.SpeedLimitKBps + "K");
        return text.ToString();
    }

    // ------------------------------------------------------------------ BitTorrent

    /// <param name="source">Magnet link, .torrent path or .torrent URL.</param>
    /// <param name="stallTimeout">Stop when no payload arrives for this long.</param>
    /// <returns>Name of the saved file or folder, or null when aria2 did not report it.</returns>
    public async Task<string?> Aria2TorrentAsync(string source, string directory, TimeSpan stallTimeout, int speedLimitKBps,
        Action<TransferProgress> progress, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        var start = NewProcess(_aria2(), Aria2Common(speedLimitKBps));
        foreach (var arg in new[]
        {
            "--dir=" + Path.GetFullPath(directory), "--follow-torrent=mem", "--bt-save-metadata=false",
            // Pieces finished by the built-in engine are hashed and kept.
            "--check-integrity=true", "--allow-overwrite=true", "--auto-file-renaming=false",
            "--seed-time=0", $"--bt-stop-timeout={(int)stallTimeout.TotalSeconds}",
            "--", File.Exists(source) ? Path.GetFullPath(source) : CleanUrl(source)
        }) start.ArgumentList.Add(arg);
        string? name = null;
        await RunAsync(start, "aria2", line =>
        {
            Report(line, progress);
            name = ParseAria2Result(line, directory) ?? name;
        }, token).ConfigureAwait(false);
        return name;
    }

    /// <summary>Reads the top-level name from aria2's final table: <c>gid|OK  |  1MiB/s|C:/dir/name/file</c>.</summary>
    internal static string? ParseAria2Result(string line, string directory)
    {
        var fields = line.Split('|', 4);
        if (fields.Length != 4 || fields[1].Trim() != "OK") return null;
        // A result that covers several files ends with "(2more)".
        var path = Regex.Replace(fields[3].Trim(), @" \(\d+more\)$", "").Replace('\\', '/');
        var root = Path.GetFullPath(directory).Replace('\\', '/').TrimEnd('/') + "/";
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        var name = path[root.Length..].Split('/')[0];
        return name.Length == 0 ? null : name;
    }

    private static string[] Aria2Common(int speedLimitKBps) =>
    [
        "--no-conf=true", "--enable-color=false", "--console-log-level=error", "--summary-interval=0",
        "--file-allocation=none", "--auto-save-interval=10", $"--stop-with-process={Environment.ProcessId}",
        $"--max-overall-download-limit={Math.Max(0, speedLimitKBps)}K"
    ];

    // ------------------------------------------------------------------ streams

    /// <summary>Saves an HLS or DASH stream with its audio, without re-encoding.</summary>
    public async Task FFmpegStreamAsync(TransferRequest request, bool audioOnly,
        Action<TransferProgress> progress, CancellationToken token)
    {
        var start = NewProcess(_ffmpeg(),
        [
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-progress", "pipe:1", "-nostats",
            // A manifest is untrusted input. Keep it away from local files.
            "-protocol_whitelist", "http,https,tcp,tls,crypto,data", "-rw_timeout", "30000000"
        ]);
        void Add(params string[] args) { foreach (var arg in args) start.ArgumentList.Add(arg); }
        if (request.UserAgent is { Length: > 0 } agent) Add("-user_agent", OneLine(agent));
        if (request.Referrer is { Length: > 0 } referrer) Add("-headers", "Referer: " + CleanUrl(referrer) + "\r\n");
        Add("-i", CleanUrl(request.Url));
        if (audioOnly) Add("-vn", "-c:a", Path.GetExtension(request.Output) == ".mp3" ? "libmp3lame" : "aac", "-b:a", "192k");
        else Add("-c", "copy", "-movflags", "+faststart");
        Add(Path.GetFullPath(request.Output));
        await RunAsync(start, "FFmpeg", line =>
        {
            if (line.StartsWith("total_size=", StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(11), CultureInfo.InvariantCulture, out var size))
                progress(new(size, 0));
        }, token).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ shared

    // [#2089b0 400.0KiB/33.2MiB(1%) CN:1 SD:2 DL:115.7KiB ETA:4m51s]
    private static readonly Regex Aria2Progress = new(
        @"\[#\w+ (?:SEED\([^)]*\)|(?<done>[\d.]+)(?<du>[KMGT]?i?B)/(?<total>[\d.]+)(?<tu>[KMGT]?i?B))(?:\([\d.]+%\))?(?:.*?CN:(?<cn>\d+))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static TransferProgress? ParseAria2(string line)
    {
        var match = Aria2Progress.Match(line);
        if (!match.Success || !match.Groups["done"].Success) return null;
        long Bytes(string value, string unit) => (long)(double.Parse(match.Groups[value].Value, CultureInfo.InvariantCulture) *
            Math.Pow(1024, "BKMGT".IndexOf(match.Groups[unit].Value[0])));
        return new(Bytes("done", "du"), Bytes("total", "tu"),
            match.Groups["cn"].Success ? int.Parse(match.Groups["cn"].Value, CultureInfo.InvariantCulture) : 0);
    }

    private static void Report(string line, Action<TransferProgress> progress)
    {
        if (ParseAria2(line) is { } value) progress(value);
    }

    private async Task RunAsync(ProcessStartInfo start, string name, Action<string>? onLine, CancellationToken token)
    {
        var result = await _runner.RunAsync(start, onStdOutLine: onLine, cancellationToken: token).ConfigureAwait(false);
        if (result.ExitCode == 0) return;
        var detail = result.StdErr.Concat(result.StdOut).LastOrDefault(line =>
            line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("curl:", StringComparison.Ordinal))?.Trim();
        if (name == "aria2" && result.ExitCode == 9) throw new FinalDownloadException("Not enough disk space.");
        throw new InvalidOperationException($"{name} stopped with code {result.ExitCode}. {detail}".TrimEnd());
    }

    private static ProcessStartInfo NewProcess(string file, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo { FileName = file, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return start;
    }

    private static async Task WatchSizeAsync(string path, Action<TransferProgress> progress, CancellationToken token)
    {
        try
        {
            while (true)
            {
                await Task.Delay(500, token).ConfigureAwait(false);
                var file = new FileInfo(path);
                if (file.Exists) progress(new(file.Length, 0));
            }
        }
        catch (OperationCanceledException) { }
    }

    private static async Task<string> WriteJobFileAsync(string content, CancellationToken token)
    {
        var path = Path.Combine(Path.GetTempPath(), "swiftgrab-" + Guid.NewGuid().ToString("N") + ".job");
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), token).ConfigureAwait(false);
        return path;
    }

    private static string CleanUrl(string url) =>
        url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? OneLine(url) : new Uri(OneLine(url)).AbsoluteUri;

    // Line breaks would add options to the job files.
    private static string OneLine(string value) => new(value.Where(c => !char.IsControl(c)).ToArray());

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
