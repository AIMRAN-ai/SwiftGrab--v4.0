using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using SwiftGrab.Models;
using SwiftGrab.Services;
using SwiftGrab.Services.VideoDownload;

namespace SwiftGrab.Tests;

public sealed class DownloadLifecycleTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("swiftgrab-test-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void PackagedBrowserExtensionContainsTheRealScripts()
    {
        BrowserExtensionManagerService.ExtractEmbeddedExtension(_directory);
        Assert.True(File.Exists(Path.Combine(_directory, "background.js")));
        Assert.True(File.Exists(Path.Combine(_directory, "content", "content.js")));
        Assert.True(File.Exists(Path.Combine(_directory, "popup", "popup.html")));
    }

    [Fact]
    public async Task MonoTorrentLoadsLocalMetadataAndReleasesTheHash()
    {
        var settings = new TorrentSettings
        {
            DefaultSavePath = _directory, EnableDht = false, EnableLocalPeerDiscovery = false,
            EnableUpnp = false, EnableNatPmp = false, ListenPort = 0, AutoStartDownloads = false,
            AdditionalTrackers = []
        };
        await using var engine = new TorrentEngine(settings, Path.Combine(_directory, "cache"));
        var path = Path.Combine(_directory, "sample.torrent");
        var torrent = "d4:infod6:lengthi3e4:name10:sample.txt12:piece lengthi16384e6:pieces20:";
        File.WriteAllBytes(path, [.. Encoding.ASCII.GetBytes(torrent),
            .. System.Security.Cryptography.SHA1.HashData("abc"u8), .. "7:privatei1eee"u8.ToArray()]);
        File.WriteAllText(Path.Combine(_directory, "sample.txt"), "abc");
        var item = await engine.AddTorrentFileAsync(path, _directory);
        Assert.Equal(3, item.TotalBytes);
        Assert.Equal("sample.txt", item.Name);
        Assert.Single(engine.Items);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TorrentCompleted += (_, _) => completed.TrySetResult();
        await engine.StartAsync(item.InfoHash);
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("abc", File.ReadAllText(Path.Combine(_directory, "sample.txt")));
        await engine.RemoveAsync(item.InfoHash);
        Assert.Empty(engine.Items);
        var magnet = await engine.AddMagnetLinkAsync($"magnet:?xt=urn:btih:{item.InfoHash}", _directory);
        Assert.Equal(item.InfoHash, magnet.InfoHash);
        await engine.RemoveAsync(magnet.InfoHash);
    }

    [Fact]
    public async Task LocalTrackerTransfersPayloadFromIndependentSeeder()
    {
        using var tracker = new TcpListener(IPAddress.Loopback, 0);
        tracker.Start();
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start();
        var seedPort = ((IPEndPoint)port.LocalEndpoint).Port;
        port.Stop();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var token = timeout.Token;
        var announce = $"http://{tracker.LocalEndpoint}/announce";
        var data = Encoding.ASCII.GetBytes("local test payload");
        var head = $"d8:announce{announce.Length}:{announce}4:infod6:lengthi{data.Length}e4:name10:sample.txt12:piece lengthi16384e6:pieces20:";
        byte[] torrent = [.. Encoding.ASCII.GetBytes(head), .. System.Security.Cryptography.SHA1.HashData(data), .. "7:privatei1eee"u8.ToArray()];
        async Task ServeTracker()
        {
            while (!token.IsCancellationRequested)
            {
                using var client = await tracker.AcceptTcpClientAsync(token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                byte[] peers = [.. "d8:intervali60e5:peers6:"u8.ToArray(), 127, 0, 0, 1, (byte)(seedPort >> 8), (byte)seedPort, (byte)'e'];
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: {peers.Length}\r\n\r\n"), token);
                await stream.WriteAsync(peers, token);
            }
        }
        var serving = ServeTracker();
        TorrentEngine Create(string name, int listenPort) => new(new TorrentSettings
        {
            EnableDht = false, EnableLocalPeerDiscovery = false, EnableUpnp = false, EnableNatPmp = false,
            AutoStartDownloads = false, AdditionalTrackers = [], ListenPort = listenPort
        }, Path.Combine(_directory, name + "-cache"));
        try
        {
            await using var seed = Create("seed", seedPort);
            await using var receiver = Create("receiver", 0);
            var seedDir = Directory.CreateDirectory(Path.Combine(_directory, "source")).FullName;
            var target = Path.Combine(_directory, "destination");
            File.WriteAllBytes(Path.Combine(seedDir, "sample.txt"), data);
            async Task Run(TorrentEngine engine, string directory)
            {
                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                engine.TorrentCompleted += (_, _) => done.TrySetResult();
                var job = await engine.AddTorrentAsync(torrent, directory, token);
                await engine.StartAsync(job.InfoHash);
                await done.Task.WaitAsync(token);
            }
            await Run(seed, seedDir);
            await Run(receiver, target);
            Assert.Equal(data, File.ReadAllBytes(Path.Combine(target, "sample.txt")));
        }
        finally
        {
            timeout.Cancel();
            try { await serving; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    [Trait("Category", "Live")]
    public async Task VerifyPublicVideoWhenRequested()
    {
        if (Environment.GetEnvironmentVariable("SWIFTGRAB_VIDEO_CHECK") != "1") return;
        var runner = ProcessRunner.Default;
        var service = new YtDlpService(new ToolsManager(runner), runner);
        const string url = "https://www.youtube.com/watch?v=aqz-KE-bpKQ";
        var info = await service.ExtractInfoAsync(url);
        Assert.True(info.IsValid, info.ErrorMessage);
        Assert.Contains(info.CombinedFormats, f => f.FormatId == "18");
        var result = await service.DownloadAsync(url, Path.Combine(_directory, "bunny.mp4"), "18");
        Assert.True(result.Success, result.ErrorMessage);
        using var stream = File.OpenRead(result.OutputPath);
        var bytes = new byte[12];
        stream.ReadExactly(bytes);
        Assert.Equal("ftyp", Encoding.ASCII.GetString(bytes, 4, 4));
        Assert.True(stream.Length > 1024 * 1024);
    }

    private static DownloadManager Manager() => new(
        () => throw new InvalidOperationException("Unexpected video request"),
        new Lazy<TorrentDownloadService>(() => throw new InvalidOperationException("Unexpected torrent request")));

    [Fact]
    public async Task ApplicationServicesValidateWithoutOpeningWindowsOrNetworkListeners()
    {
        var services = new ServiceCollection();
        App.ConfigureServices(services);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true, ValidateScopes = true
        });
        var manager = provider.GetRequiredService<DownloadManager>();
        Assert.Equal(0, manager.ActiveDownloadCount);
        Assert.False(provider.GetRequiredService<Lazy<TorrentDownloadService>>().IsValueCreated);
    }

    [Fact]
    public void HistoryPreservesRoutingAndNeverCompletesInterruptedJobs()
    {
        var history = new DownloadHistoryService(_directory);
        history.Save(new[]
        {
            new DownloadItem { Kind = DownloadKind.Video, FormatSelector = "137+140", Status = DownloadStatus.Failed, ErrorMessage = "tool failed" },
            new DownloadItem { Kind = DownloadKind.Torrent, TorrentDirectory = _directory, Status = DownloadStatus.Pending },
            new DownloadItem { Status = DownloadStatus.Downloading, TotalBytes = 128, DownloadedBytes = 32,
                Validator = "\"a\"", Segments = [new DownloadSegment { End = 127, Downloaded = 32 }] }
        });

        var items = history.LoadAsDownloadItems();
        Assert.Equal(DownloadStatus.Failed, items[0].Status);
        Assert.Equal("137+140", items[0].FormatSelector);
        Assert.Equal("tool failed", items[0].ErrorMessage);
        Assert.Equal(DownloadKind.Torrent, items[1].Kind);
        Assert.Equal(_directory, items[1].TorrentDirectory);
        Assert.Equal(DownloadStatus.Pending, items[1].Status);
        Assert.Equal(DownloadStatus.Paused, items[2].Status);
        Assert.Equal(25, items[2].Progress);
        Assert.Equal(32, Assert.Single(items[2].Segments!).Downloaded);
    }

    [Theory]
    [InlineData("magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567")]
    [InlineData("https://example.invalid/media.TORRENT?signature=123")]
    public void TorrentRequestsBypassHttp(string url)
    {
        var item = Manager().AddDownload(url, _directory, "General", "", false);
        Assert.Equal(DownloadKind.Torrent, item.Kind);
        Assert.Equal(_directory, item.TorrentDirectory);
    }

    [Fact]
    public async Task RetryUsesSelectedVideoAndAudioAndRejectsPartialOutput()
    {
        var runner = new FakeProcessRunner().Enqueue(0).Enqueue(0);
        var manager = new DownloadManager(
            () => new YtDlpService(new ToolsManager(runner), runner, true), new Lazy<TorrentDownloadService>());
        var path = Path.Combine(_directory, "clip.mp4");
        File.WriteAllText(path + ".part", "unfinished");
        var item = new DownloadItem { Kind = DownloadKind.Video, FilePath = path,
            Url = "https://example.invalid/video", FormatSelector = "137+140" };
        await manager.StartDownloadAsync(item);
        Assert.Equal(DownloadStatus.Failed, item.Status);
        Assert.Equal(0, manager.ActiveDownloadCount);
        File.WriteAllText(path, "video");
        await manager.StartDownloadAsync(item);
        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(2, runner.Invocations.Count);
        Assert.All(runner.Invocations, i => Assert.Contains("-f 137+140", i.Arguments));
    }

    [Fact]
    public void AudioSelectionProducesMp3InsteadOfVideoRemux()
    {
        var args = YtDlpArguments.Build(new YtDlpInvocation
        {
            Url = "https://example.invalid", AudioOnly = true, FFmpegDirectory = _directory,
            FormatSelector = "140", OutputPathWithoutExtension = "clip"
        });
        Assert.Contains("--extract-audio --audio-format mp3", args);
        Assert.DoesNotContain("--remux-video", args);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task LoopbackHttpValidatesEveryResponseBeforePublishing(bool ranges, bool ignoreRange, bool html = false)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var payload = html ? "  <!DOCTYPE html><html>Sign in</html>" : "abcdefghijklmnopqrstuv0123456789";
        var url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/test.bin";
        async Task ServeAsync()
        {
            while (!token.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(token);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                string? range = null;
                while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
                    if (header.StartsWith("Range: bytes=")) range = header[13..];
                var data = payload;
                var response = "200 OK";
                if (ranges && range != null && (!ignoreRange || range == "0-0"))
                {
                    var ends = range.Split('-').Select(int.Parse).ToArray();
                    data = payload[ends[0]..(ends[1]+1)];
                    response = $"206 Partial Content\r\nContent-Range: bytes {range}/{payload.Length}";
                }
                var message = $"HTTP/1.1 {response}\r\nContent-Length: {data.Length}\r\nETag: \"v1\"\r\nConnection: close\r\n\r\n{data}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(message), token);
            }
        }
        var serving = ServeAsync();
        var manager = Manager();
        var item = manager.AddDownload(url, _directory, "General", "", false);
        try
        {
            await manager.StartDownloadAsync(item).WaitAsync(token);
            Assert.Equal(0, manager.ActiveDownloadCount);
            Assert.Equal(Path.Combine(_directory, "test.bin"), item.FilePath);
            if (ignoreRange || html)
            {
                Assert.Equal(DownloadStatus.Failed, item.Status);
                Assert.False(File.Exists(item.FilePath));
            }
            else
            {
                Assert.True(item.Status == DownloadStatus.Completed, item.ErrorMessage);
                Assert.Equal(payload, File.ReadAllText(item.FilePath));
            }
        }
        finally
        {
            timeout.Cancel();
            try { await serving; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task ImmediatePauseAndCancelReleaseRegistration()
    {
        var manager = Manager();
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var item = manager.AddDownload($"http://{server.LocalEndpoint}/test", _directory, "General", "", false);
        var run = manager.StartDownloadAsync(item);
        manager.PauseDownload(item);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(DownloadStatus.Paused, item.Status);
        var retry = manager.StartDownloadAsync(item);
        await manager.CancelDownloadAsync(item).WaitAsync(TimeSpan.FromSeconds(5));
        await retry;
        Assert.Equal(DownloadStatus.Canceled, item.Status);
        Assert.Equal(0, manager.ActiveDownloadCount);
    }
}
