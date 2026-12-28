using System.IO;
using System.Text;
using System.Text.Json;
using SwiftGrab.Models;
using SwiftGrab.Services;

namespace SwiftGrab.Tests;

public class LaunchTests
{
    private static MemoryStream Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        return new MemoryStream([.. BitConverter.GetBytes(body.Length), .. body]);
    }

    private static string Reply(MemoryStream output)
    {
        var bytes = output.ToArray();
        Assert.Equal(bytes.Length - 4, BitConverter.ToInt32(bytes, 0));
        using var json = JsonDocument.Parse(bytes.AsMemory(4));
        return json.RootElement.GetProperty("status").GetString()!;
    }

    [Theory]
    [InlineData("""{"action":"launch"}""", true, "ok", 1)]
    [InlineData("""{"action":"launch"}""", false, "error", 1)]
    [InlineData("""{"action":"delete"}""", true, "error", 0)]
    [InlineData("not json", true, "error", 0)]
    public void BrowserHelperStartsTheApplicationOnlyOnRequest(string message, bool starts, string expected, int calls)
    {
        var started = 0;
        var output = new MemoryStream();
        BrowserLaunchHost.Run([NativeHostBridgeService.ExtensionOrigin + "/", "--parent-window=0"], Frame(message), output,
            () => { started++; return starts; });
        Assert.Equal(expected, Reply(output));
        Assert.Equal(calls, started);
    }

    [Fact]
    public void BrowserHelperIgnoresOtherExtensions()
    {
        var output = new MemoryStream();
        Assert.Equal(1, BrowserLaunchHost.Run(["chrome-extension://abcdefghijklmnopabcdefghijklmnop/"],
            Frame("""{"action":"launch"}"""), output, () => throw new InvalidOperationException()));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void HostManifestNamesTheExecutableAndOnlyOurExtension()
    {
        using var json = JsonDocument.Parse(BrowserRegistration.CreateManifest(@"C:\Program Files\SwiftGrab\SwiftGrab.exe"));
        Assert.Equal(@"C:\Program Files\SwiftGrab\SwiftGrab.exe", json.RootElement.GetProperty("path").GetString());
        Assert.Equal(NativeHostBridgeService.ExtensionOrigin + "/",
            Assert.Single(json.RootElement.GetProperty("allowed_origins").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task SecondLaunchHandsItsArgumentsToTheFirst()
    {
        var name = "SwiftGrabTest" + Guid.NewGuid().ToString("N");
        var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        SingleInstance.Activated = args => received.TrySetResult(args);
        // The mutex belongs to a thread, so each claim gets its own.
        var release = new ManualResetEventSlim();
        var claimed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new Thread(() =>
        {
            using var instance = SingleInstance.Claim([], name, name);
            claimed.SetResult(instance != null);
            release.Wait();
        });
        first.Start();
        try
        {
            Assert.True(await claimed.Task);
            Assert.Null(await Task.Run(() => SingleInstance.Claim(["magnet:?xt=urn:btih:é"], name, name)));
            Assert.Equal(["magnet:?xt=urn:btih:é"], await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            release.Set();
            first.Join();
            SingleInstance.Activated = null;
        }
    }

    [Fact]
    public void ProtocolLinksCarryTheWholeRequest()
    {
        Assert.True(BrowserJob.TryParseProtocol("swiftgrab://download?kind=video&quality=1080p&title=A%20%26%20B" +
            "&url=https%3A%2F%2Fexample.org%2Fwatch%3Fid%3D1%26x%3D2&mediaUrl=https%3A%2F%2Fcdn.example.org%2Fa.m3u8", out var job));
        Assert.Equal(DownloadKind.Video, job.Kind);
        Assert.Equal("https://example.org/watch?id=1&x=2", job.Url);
        Assert.Equal("https://cdn.example.org/a.m3u8", job.MediaUrl);
        Assert.Equal("1080p", job.Quality);
        Assert.Equal("A & B", job.Title);
        Assert.True(BrowserJob.TryParseProtocol("swiftgrab://download?url=magnet%3A%3Fxt%3Durn%3Abtih%3A0123456789abcdef0123456789abcdef01234567", out job));
        Assert.Equal(DownloadKind.Torrent, job.Kind);
        Assert.False(BrowserJob.TryParseProtocol("swiftgrab://download?url=file%3A%2F%2F%2FC%3A%2Fx.torrent", out _));
        Assert.False(BrowserJob.TryParseProtocol("swiftgrab://https://example.org/a.zip", out _));
        Assert.False(BrowserJob.TryParseProtocol("https://example.org/download?url=https%3A%2F%2Fexample.org", out _));
    }
}
