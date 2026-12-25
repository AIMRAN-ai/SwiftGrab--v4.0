using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SwiftGrab.Services;
using SwiftGrab.Models;

namespace SwiftGrab.Tests;

public class BrowserTests
{
    [Theory]
    [InlineData("https://music.youtube.com/watch?list=123&v=aqz-KE-bpKQ", DownloadKind.Video)]
    [InlineData("https://www.youtube.com/live/aqz-KE-bpKQ", DownloadKind.Video)]
    [InlineData("https://example.org/video.mpd?token=1", DownloadKind.Video)]
    [InlineData("magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567", DownloadKind.Torrent)]
    [InlineData("https://example.org/file.TORRENT?x=1", DownloadKind.Torrent)]
    [InlineData("https://example.org/clip.mp4", DownloadKind.Http)]
    public void Routes(string url, DownloadKind kind)
    {
        Assert.True(BrowserJob.TryParse(JsonSerializer.Serialize(new { url }), false, out var job));
        Assert.Equal(kind, job.Kind);
        Assert.Equal(url, job.Url);
    }

    [Fact]
    public async Task BridgeChecksOriginAndAcknowledgesOnlyAcceptedJobs()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        var url = $"http://{socket.LocalEndpoint}/";
        socket.Stop();
        using var bridge = new NativeHostBridgeService { ListenPrefix = url };
        bridge.Start();
        Assert.True(bridge.IsRunning);
        using var http = new HttpClient { BaseAddress = new Uri(url) };
        async Task<string> Post(string path, string body)
        {
            using var response = await http.PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"));
            if (response.StatusCode == HttpStatusCode.Forbidden) return "forbidden";
            using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return data.RootElement.GetProperty("status").GetString()!;
        }
        const string payload = """{"pageUrl":"https://example.org/watch?id=12","quality":"720p"}""";
        Assert.Equal("forbidden", await Post("api/video", payload));
        http.DefaultRequestHeaders.Add("Origin", NativeHostBridgeService.ExtensionOrigin);
        Assert.Equal("busy", await Post("api/video", payload));
        BrowserJob? accepted = null;
        bridge.Accept = job => { accepted = job; return true; };
        Assert.Equal("error", await Post("api/download", """{"url":"file:///C:/test.torrent"}"""));
        Assert.Null(accepted);
        Assert.Equal("ok", await Post("api/video", payload));
        Assert.Equal(new BrowserJob("https://example.org/watch?id=12", DownloadKind.Video, "720p"), accepted);
        await bridge.StopAsync();
    }
}
