using System.IO;
using System.Net;
using System.Net.Http;
using SwiftGrab.Models;
using SwiftGrab.Services;
using SwiftGrab.Services.Engines;
using SwiftGrab.Services.VideoDownload;

namespace SwiftGrab.Tests;

public sealed class EngineTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("swiftgrab-engine-").FullName;
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static DownloadEngine Engine(string name, List<string> log, Exception? failure = null) => new(name, _ =>
    {
        log.Add(name);
        return failure == null ? Task.CompletedTask : Task.FromException(failure);
    });

    [Fact]
    public async Task ChainStopsAtTheFirstEngineThatWorks()
    {
        var log = new List<string>();
        var switches = new List<string?>();
        await EngineChain.RunAsync([Engine("a", log, new IOException("reset")), Engine("b", log), Engine("c", log)],
            null, (_, reason) => switches.Add(reason), default);
        Assert.Equal(["a", "b"], log);
        Assert.Equal([null, "a: reset"], switches);
    }

    [Fact]
    public async Task ResumedChainStartsAtItsLastEngineAndStillTriesTheOthers()
    {
        var log = new List<string>();
        await EngineChain.RunAsync([Engine("a", log), Engine("b", log, new IOException("x")), Engine("c", log, new IOException("y"))],
            "b", (_, _) => { }, default);
        Assert.Equal(["b", "c", "a"], log);
    }

    [Fact]
    public async Task ChainDoesNotSwitchAfterFinalFailuresOrCancellation()
    {
        foreach (var error in new Exception[]
        {
            new FinalDownloadException("DRM"), new WebPageException("page"), new UnauthorizedAccessException(),
            new HttpRequestException("gone", null, HttpStatusCode.NotFound), new IOException("full", unchecked((int)0x80070070))
        })
        {
            var log = new List<string>();
            var thrown = await Assert.ThrowsAsync(error.GetType(), () => EngineChain.RunAsync(
                [Engine("a", log, error), Engine("b", log)], null, (_, _) => { }, default));
            Assert.Same(error, thrown);
            Assert.Equal(["a"], log);
        }

        using var stop = new CancellationTokenSource();
        var after = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EngineChain.RunAsync(
            [new("a", _ => { stop.Cancel(); throw new IOException("closed"); }), Engine("b", after)], null, (_, _) => { }, stop.Token));
        Assert.Empty(after);
    }

    [Fact]
    public async Task TotalFailureKeepsTheFirstReasonAndNamesEveryEngine()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => EngineChain.RunAsync(
            [Engine("a", [], new IOException("first reason")), Engine("b", [], new IOException("second"))], null, (_, _) => { }, default));
        Assert.Contains("first reason", error.Message);
        Assert.Contains("b", error.Message);
    }

    [Theory]
    [InlineData("[#f67e63 7.9MiB/28MiB(27%) CN:4 DL:3.9MiB ETA:5s]", 8283750, 29360128, 4)]
    [InlineData("[#2089b0 400.0KiB/33.2MiB(1%) CN:1 SD:2 DL:115.7KiB ETA:4m51s]", 409600, 34812723, 1)]
    [InlineData("[#2089b0 0B/0B CN:0 SD:0 DL:0B]", 0, 0, 0)]
    public void ReadsAria2Progress(string line, long done, long total, int peers) =>
        Assert.Equal(new TransferProgress(done, total, peers), ExternalEngines.ParseAria2(line));

    [Fact]
    public void ReadsAria2ResultName()
    {
        var root = _directory.Replace('\\', '/');
        Assert.Equal("album", ExternalEngines.ParseAria2Result($"2089b0|OK  |   1.0MiB/s|{root}/album/01.mp3 (2more)", _directory));
        Assert.Equal("one.bin", ExternalEngines.ParseAria2Result($"2089b0|OK  |   1.0MiB/s|{root}/one.bin", _directory));
        Assert.Null(ExternalEngines.ParseAria2Result("gid   |stat|avg speed  |path/URI", _directory));
        Assert.Null(ExternalEngines.ParseAria2Result("2089b0|OK  |   1.0MiB/s|[MEMORY][METADATA]name", _directory));
    }

    [Fact]
    public void JobFilesCannotGainOptionsFromUntrustedValues()
    {
        var request = new TransferRequest("https://example.invalid/a b", Path.Combine(_directory, "x.bin"))
        {
            Referrer = "https://example.invalid/\nout=evil", UserAgent = "a\r\n dir=C:\\",
            Credentials = new NetworkCredential("me", "p\"\\\nurl = \"file:///C:/")
        };
        var aria2 = ExternalEngines.BuildAria2Job(request);
        Assert.StartsWith("https://example.invalid/a%20b\n", aria2);
        Assert.Single(aria2.Split('\n'), line => line.StartsWith(" out="));
        Assert.Single(aria2.Split('\n'), line => line.StartsWith(" dir="));
        var curl = ExternalEngines.BuildCurlConfig(request);
        Assert.Single(curl.Split('\n'), line => line.StartsWith("url"));
        Assert.Contains("user = \"me:p\\\"\\\\url = \\\"file:///C:/\"", curl);
    }

    [Theory]
    [InlineData("1080p", "res:1080,", false)]
    [InlineData("4K", "res:2160,", false)]
    [InlineData("8k", "res:4320,", false)]
    [InlineData("144p", "res:144,", false)]
    [InlineData("best", "res,", false)]
    [InlineData(null, "res,", false)]
    [InlineData("nonsense", "res,", false)]
    [InlineData("mp3", null, true)]
    [InlineData("m4a", "acodec:aac", true)]
    public void EveryQualityRequestsSound(string? quality, string? sort, bool audioOnly)
    {
        var choice = VideoQuality.Parse(quality);
        Assert.Equal(audioOnly, choice.AudioOnly);
        Assert.Equal(audioOnly ? "ba/b" : "bv*+ba/b", choice.Selector);
        if (sort == null) Assert.Null(choice.Sort); else Assert.StartsWith(sort, choice.Sort);
    }

    [Fact]
    public void AacIsPreferredOverHigherBitrateOpus()
    {
        var info = new VideoInfo
        {
            AudioFormats = [new() { FormatId = "251", Extension = "webm", AudioCodec = "opus", AudioBitrate = 160_000 },
                new() { FormatId = "139", Extension = "m4a", AudioCodec = "mp4a.40.5", AudioBitrate = 48_000 },
                new() { FormatId = "140", Extension = "m4a", AudioCodec = "mp4a.40.2", AudioBitrate = 128_000 }]
        };
        Assert.Equal("140", info.GetBestAudioFormat()!.FormatId);
    }

    [Theory]
    [InlineData("download.php", "report \"final\".pdf", null, null, "report final.pdf")]
    [InlineData("a.bin", "..\\..\\evil.exe", null, null, "evil.exe")]
    [InlineData("a.bin", "r\u00c3\u00a9sum\u00c3\u00a9.pdf", null, null, "r\u00e9sum\u00e9.pdf")]
    [InlineData("setup.exe", null, "https://cdn.invalid/x/other.zip", "application/zip", "setup.exe")]
    [InlineData("latest", null, "https://cdn.invalid/x/tool-1.2.zip", null, "tool-1.2.zip")]
    [InlineData("get.php", null, "https://cdn.invalid/get.php", "video/mp4", "get.mp4")]
    [InlineData("12345", null, null, "application/pdf", "12345.pdf")]
    public void ImprovesAutomaticNames(string current, string? disposition, string? final, string? type, string expected) =>
        Assert.Equal(expected, FileNaming.Improve(current, disposition, final == null ? null : new Uri(final), type));

    [Fact]
    public void NamesAreSafeAndUnique()
    {
        Assert.Equal("_CON.txt", FileNaming.MakeSafe("CON.txt"));
        Assert.EndsWith(".mkv", FileNaming.MakeSafe(new string('x', 300) + ".mkv"));
        Assert.Equal(140, FileNaming.MakeSafe(new string('x', 300) + ".mkv").Length);
        File.WriteAllText(Path.Combine(_directory, "clip.webm"), "");
        var wanted = Path.Combine(_directory, "clip.mp4");
        Assert.Equal(wanted, FileNaming.Unique(wanted));
        Assert.Equal(Path.Combine(_directory, "clip (1).mp4"), FileNaming.Unique(wanted, media: true));
        Assert.Equal(Path.Combine(_directory, "clip (2).mp4"),
            FileNaming.Unique(wanted, media: true, p => p.EndsWith("clip (1).mp4")));
    }

    [Fact]
    public void MagnetsGainTrackersOnlyWhenTheyHaveNone()
    {
        const string bare = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567";
        Assert.Equal(bare + "&tr=udp%3A%2F%2Ft.invalid%3A1%2Fannounce", MagnetLinkParser.WithTrackers(bare, ["udp://t.invalid:1/announce"]));
        Assert.Equal(bare + "&tr=x", MagnetLinkParser.WithTrackers(bare + "&tr=x", ["y"]));
        Assert.Equal("C:\\a.torrent", MagnetLinkParser.WithTrackers("C:\\a.torrent", ["y"]));
    }

    [Fact]
    public void ToolLookupPrefersTheLocalCopyAndFallsBackToTheBundledOne()
    {
        var local = Directory.CreateDirectory(Path.Combine(_directory, "local")).FullName;
        var bundled = Directory.CreateDirectory(Path.Combine(_directory, "bundled")).FullName;
        Assert.Equal(Path.Combine(local, "t.exe"), ToolsManager.Locate(local, bundled, "t.exe"));
        File.WriteAllText(Path.Combine(bundled, "t.exe"), "x");
        File.WriteAllText(Path.Combine(local, "t.exe"), "");
        Assert.Equal(Path.Combine(bundled, "t.exe"), ToolsManager.Locate(local, bundled, "t.exe"));
        File.WriteAllText(Path.Combine(local, "t.exe"), "x");
        Assert.Equal(Path.Combine(local, "t.exe"), ToolsManager.Locate(local, bundled, "t.exe"));
    }

    [Fact]
    public void ReadsPublishedChecksumsInBothFormats()
    {
        var (a, b) = (new string('a', 64), new string('b', 64));
        Assert.Equal(b, ToolsManager.FindSha256($"{a}  yt-dlp\n{b}  yt-dlp.exe\n", "yt-dlp.exe"));
        Assert.Null(ToolsManager.FindSha256($"{a}  other\n", "yt-dlp.exe"));
        Assert.Equal(a, ToolsManager.FindSha256($"\r\nAlgorithm : SHA256\r\nHash      : {a}\r\nPath      : C:\\deno.zip\r\n"));
    }

    [Fact]
    public async Task UnreadableBrowserCookiesDoNotBlockThePublicVideo()
    {
        var runner = new FakeProcessRunner()
            .Enqueue(1, stderr: ["ERROR: Could not copy Chrome cookie database. See https://example.invalid"]).Enqueue(0);
        var path = Path.Combine(_directory, "clip.mp4");
        File.WriteAllText(path, "video");
        var service = new YtDlpService(new ToolsManager(runner), runner, true)
        {
            SettingsOverride = new AppSettings { CookieBrowser = "chrome" }
        };
        var result = await service.DownloadAsync("https://example.invalid/v", path);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("--cookies-from-browser", runner.Invocations[0].Arguments);
        Assert.DoesNotContain("--cookies-from-browser", runner.Invocations[1].Arguments);
    }
}
