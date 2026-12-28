using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using SwiftGrab.Models;
using SwiftGrab.Services;
using SwiftGrab.Services.Engines;

namespace SwiftGrab.Tests;

internal static class Tools
{
    public static readonly string? Missing = new[] { ToolsManager.YtDlpPath, ToolsManager.FFmpegPath, ToolsManager.FFprobePath, ToolsManager.Aria2Path }
        .FirstOrDefault(path => !File.Exists(path)) is { } path ? $"{Path.GetFileName(path)} is not installed." : null;
}

public sealed class ToolFactAttribute : FactAttribute { public ToolFactAttribute() => Skip = Tools.Missing; }
public sealed class ToolTheoryAttribute : TheoryAttribute { public ToolTheoryAttribute() => Skip = Tools.Missing; }

/// <summary>
/// Whole downloads with the real yt-dlp, FFmpeg and aria2 against servers on this computer.
/// They need the tools in a "tools" folder beside the tests and are reported as skipped without them.
/// </summary>
[Trait("Category", "Tools")]
public sealed class RealToolTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("swiftgrab-tools-").FullName;
    private readonly string _site;
    private readonly string _saved;
    private readonly HttpListener _server = new();
    private readonly string _root;
    private readonly ConcurrentQueue<string> _requests = new();
    private Func<HttpListenerContext, bool>? _intercept;

    public RealToolTests()
    {
        _site = Directory.CreateDirectory(Path.Combine(_directory, "site")).FullName;
        _saved = Directory.CreateDirectory(Path.Combine(_directory, "saved")).FullName;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _root = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }
        _server.Prefixes.Add(_root);
        _server.Start();
        _ = ServeAsync();
    }

    public void Dispose()
    {
        _server.Close();
        Directory.Delete(_directory, recursive: true);
    }

    private async Task ServeAsync()
    {
        while (_server.IsListening)
        {
            HttpListenerContext context;
            try { context = await _server.GetContextAsync(); }
            catch (Exception) { return; }
            _ = Task.Run(async () =>
            {
                try { await AnswerAsync(context); } catch (Exception) { context.Response.Abort(); }
            });
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        _requests.Enqueue($"{request.HttpMethod} {request.Url!.AbsolutePath} {request.UserAgent}");
        if (_intercept?.Invoke(context) == true) return;
        var path = Path.Combine(_site, request.Url.AbsolutePath.TrimStart('/'));
        if (!File.Exists(path)) { response.StatusCode = 404; response.Close(); return; }
        var data = await File.ReadAllBytesAsync(path);
        response.ContentType = Path.GetExtension(path) switch
        {
            ".mp4" => "video/mp4", ".html" => "text/html", ".m3u8" => "application/vnd.apple.mpegurl",
            ".ts" => "video/mp2t", _ => "application/octet-stream"
        };
        response.AddHeader("Accept-Ranges", "bytes");
        response.AddHeader("ETag", "\"v1\"");
        if (request.Headers["Range"] is { } range && range.StartsWith("bytes="))
        {
            var ends = range[6..].Split('-');
            var from = int.Parse(ends[0]);
            var to = ends[1].Length == 0 ? data.Length - 1 : Math.Min(int.Parse(ends[1]), data.Length - 1);
            response.StatusCode = 206;
            response.AddHeader("Content-Range", $"bytes {from}-{to}/{data.Length}");
            data = data[from..(to + 1)];
        }
        response.ContentLength64 = data.Length;
        if (request.HttpMethod != "HEAD") await response.OutputStream.WriteAsync(data);
        response.Close();
    }

    private static void Refuse(HttpListenerContext context, int code)
    {
        context.Response.StatusCode = code;
        context.Response.Close();
    }

    private static async Task<string> RunAsync(string tool, params string[] arguments)
    {
        var start = new ProcessStartInfo { FileName = tool };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var run = await ProcessRunner.Default.RunAsync(start, timeoutSeconds: 60);
        Assert.True(run.ExitCode == 0, string.Join('\n', run.StdErr));
        return string.Join('\n', run.StdOut);
    }

    private Task<string> FFmpegAsync(params string[] arguments) =>
        RunAsync(ToolsManager.FFmpegPath, ["-hide_banner", "-nostdin", "-y", "-loglevel", "error", .. arguments]);

    private static string[] Picture(string size) => ["-f", "lavfi", "-i", $"testsrc=size={size}:rate=10:duration=3"];
    private static readonly string[] Sound = ["-f", "lavfi", "-i", "sine=frequency=440:duration=3"];

    private Task<string> StreamsAsync(string path) => RunAsync(ToolsManager.FFprobePath, "-v", "error",
        "-show_entries", "stream=codec_type,codec_name,height", "-of", "compact=nk=1:p=0", path);

    private static DownloadManager Manager(TimeSpan? torrentStall = null, TorrentDownloadService? torrents = null)
    {
        var runner = ProcessRunner.Default;
        var tools = new ToolsManager(runner);
        return new DownloadManager(() => new YtDlpService(tools, runner), new Lazy<TorrentDownloadService>(() => torrents!),
            new ExternalEngines(runner)) { TorrentStallTimeout = torrentStall ?? TimeSpan.FromMinutes(3) };
    }

    private static async Task FinishAsync(DownloadManager manager, DownloadItem item)
    {
        await manager.StartDownloadAsync(item).WaitAsync(TimeSpan.FromSeconds(90));
        Assert.True(item.Status == DownloadStatus.Completed, item.ErrorMessage);
    }

    [ToolTheory]
    [InlineData("360p", "360")]
    [InlineData("240p", "240")]
    [InlineData("144p", "144")]
    [InlineData("best", "360")]
    [InlineData("4K", "360")]
    public async Task StreamWithSeparateSoundIsSavedWithSoundInEveryQuality(string quality, string height)
    {
        var playlist = "#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",NAME=\"en\",DEFAULT=YES,URI=\"sound.m3u8\"\n";
        foreach (var (size, h, rate) in new[] { ("640x360", 360, 800000), ("426x240", 240, 400000), ("256x144", 144, 200000) })
        {
            await FFmpegAsync([.. Picture(size), "-c:v", "libx264", "-pix_fmt", "yuv420p", "-f", "hls", "-hls_time", "1",
                "-hls_playlist_type", "vod", "-hls_segment_filename", Path.Combine(_site, $"v{h}_%d.ts"), Path.Combine(_site, $"v{h}.m3u8")]);
            playlist += $"#EXT-X-STREAM-INF:BANDWIDTH={rate},RESOLUTION={size},CODECS=\"avc1.64001e,mp4a.40.2\",AUDIO=\"a\"\nv{h}.m3u8\n";
        }
        await FFmpegAsync([.. Sound, "-c:a", "aac", "-f", "hls", "-hls_time", "1", "-hls_playlist_type", "vod",
            "-hls_segment_filename", Path.Combine(_site, "s_%d.ts"), Path.Combine(_site, "sound.m3u8")]);
        File.WriteAllText(Path.Combine(_site, "movie.m3u8"), playlist);

        var manager = Manager();
        var item = manager.AddVideoDownloadFromUrl(_root + "movie.m3u8", _saved, quality);
        await FinishAsync(manager, item);
        Assert.EndsWith(".mp4", item.FilePath);
        var streams = await StreamsAsync(item.FilePath);
        Assert.Contains($"h264|video|{height}", streams);
        Assert.Contains("aac|audio", streams);
    }

    [ToolTheory]
    [InlineData("libopus", "best", ".mp4", "aac|audio")]
    [InlineData("aac", "mp3", ".mp3", "mp3|audio")]
    [InlineData("aac", "m4a", ".m4a", "aac|audio")]
    public async Task SoundIsPlayableOnWindows(string codec, string quality, string extension, string expected)
    {
        await FFmpegAsync([.. Picture("320x240"), .. Sound, "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", codec, "-shortest",
            Path.Combine(_site, "clip.mp4")]);
        var manager = Manager();
        var item = manager.AddVideoDownloadFromUrl(_root + "clip.mp4", _saved, quality);
        await FinishAsync(manager, item);
        Assert.Equal(extension, Path.GetExtension(item.FilePath));
        Assert.Contains(expected, await StreamsAsync(item.FilePath));
        Assert.Single(Directory.GetFiles(_saved));
    }

    [ToolFact]
    public async Task SilentSourceIsSavedAndReported()
    {
        await FFmpegAsync([.. Picture("320x240"), "-c:v", "libx264", "-pix_fmt", "yuv420p", Path.Combine(_site, "clip.mp4")]);
        var manager = Manager();
        var item = manager.AddVideoDownloadFromUrl(_root + "clip.mp4", _saved);
        await FinishAsync(manager, item);
        Assert.Contains("no audio track", item.StatusDetail);
    }

    [ToolFact]
    public async Task CapturedMediaTakesOverWhenThePageCannotBeRead()
    {
        await FFmpegAsync([.. Picture("320x240"), .. Sound, "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest",
            Path.Combine(_site, "media.mp4")]);
        File.WriteAllText(Path.Combine(_site, "watch.html"), "<html><body>Loading</body></html>");
        var manager = Manager();
        var item = manager.AddVideoDownloadFromUrl(_root + "watch.html", _saved, "best",
            _root + "media.mp4", _root + "watch.html", "Holiday: part 1");
        await FinishAsync(manager, item);
        Assert.Equal("Holiday part 1.mp4", item.FileName);
        Assert.Contains("aac|audio", await StreamsAsync(item.FilePath));
    }

    [ToolFact]
    public async Task PlainLinkToAVideoPageBecomesAVideoDownload()
    {
        await FFmpegAsync([.. Picture("320x240"), .. Sound, "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest",
            Path.Combine(_site, "media.mp4")]);
        File.WriteAllText(Path.Combine(_site, "page.html"),
            "<html><head><title>My clip</title></head><body><video src=\"/media.mp4\"></video></body></html>");
        var manager = Manager();
        var item = manager.AddDownload(_root + "page.html", _saved, "General", "", false);
        await FinishAsync(manager, item);
        Assert.Equal(DownloadKind.Video, item.Kind);
        Assert.Contains("aac|audio", await StreamsAsync(item.FilePath));
    }

    [ToolFact]
    public async Task Aria2TakesOverWhenTheServerRefusesTheBuiltInEngine()
    {
        var data = RandomNumberGenerator.GetBytes(5_000_000);
        File.WriteAllBytes(Path.Combine(_site, "big.bin"), data);
        _intercept = context =>
        {
            if (context.Request.UserAgent?.StartsWith("aria2") == true) return false;
            Refuse(context, 403);
            return true;
        };
        var manager = Manager();
        var item = manager.AddDownload(_root + "big.bin", _saved, "General", "", false);
        await FinishAsync(manager, item);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath));
        Assert.Equal([item.FilePath], Directory.GetFiles(_saved));
    }

    [ToolFact]
    public async Task Aria2TakesOverAStalledTorrentAndNamesIt()
    {
        var trackerUrl = _root + "announce";
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start();
        var seedPort = ((IPEndPoint)port.LocalEndpoint).Port;
        port.Stop();
        // Only aria2 (and the seeder) learn about peers, so the built-in engine stalls.
        _intercept = context =>
        {
            if (context.Request.Url!.AbsolutePath != "/announce") return false;
            var aria2 = context.Request.RawUrl!.Contains("peer_id=A2-");
            byte[] peers = aria2
                ? [.. "d8:intervali60e5:peers6:"u8.ToArray(), 127, 0, 0, 1, (byte)(seedPort >> 8), (byte)seedPort, (byte)'e']
                : "d8:intervali60e5:peers0:e"u8.ToArray();
            context.Response.ContentLength64 = peers.Length;
            context.Response.OutputStream.Write(peers);
            context.Response.Close();
            return true;
        };
        var data = RandomNumberGenerator.GetBytes(40_000);
        var pieces = data.Chunk(16384).SelectMany(SHA1.HashData).ToArray();
        byte[] torrent = [.. Encoding.ASCII.GetBytes($"d8:announce{trackerUrl.Length}:{trackerUrl}4:infod6:lengthi{data.Length}e4:name10:sample.bin12:piece lengthi16384e6:pieces{pieces.Length}:"),
            .. pieces, .. "7:privatei1eee"u8.ToArray()];
        TorrentSettings Settings(int listen) => new()
        {
            EnableDht = false, EnableLocalPeerDiscovery = false, EnableUpnp = false, EnableNatPmp = false,
            AutoStartDownloads = false, AdditionalTrackers = [], ListenPort = listen
        };
        var source = Directory.CreateDirectory(Path.Combine(_directory, "seed")).FullName;
        File.WriteAllBytes(Path.Combine(source, "sample.bin"), data);
        await using var seed = new TorrentEngine(Settings(seedPort), Path.Combine(_directory, "seed-cache"));
        var seeding = await seed.AddTorrentAsync(torrent, source);
        await seed.StartAsync(seeding.InfoHash);

        var file = Path.Combine(_directory, "job.torrent");
        File.WriteAllBytes(file, torrent);
        await using var torrents = new TorrentDownloadService(Settings(0));
        var manager = Manager(TimeSpan.FromSeconds(3), torrents);
        var item = manager.AddTorrent(file, _saved, startImmediately: false);
        await FinishAsync(manager, item);
        Assert.Equal("sample.bin", item.FileName);
        Assert.Equal(data, File.ReadAllBytes(item.FilePath));
        Assert.Contains(_requests, r => r.Contains("/announce aria2/"));
    }
}
