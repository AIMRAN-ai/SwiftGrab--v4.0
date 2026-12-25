using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SwiftGrab.Services;
using SwiftGrab.Services.VideoDownload;
using Xunit;

namespace SwiftGrab.Tests;

/// <summary>
/// Behavioural tests for <see cref="YtDlpService"/> driven entirely through
/// <see cref="FakeProcessRunner"/> - no yt-dlp binary is required.
/// </summary>
public class YtDlpServiceTests : IDisposable
{
    private const string SampleUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

    private readonly string _tempDir;

    public YtDlpServiceTests()
    {
        YtDlpService.ClearClientRungCache();
        _tempDir = Path.Combine(Path.GetTempPath(), "swiftgrab-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Test cleanup is best-effort.
        }
    }

    /// <summary>
    /// Builds the service over a fake runner, with tool provisioning suppressed so the
    /// tests never attempt to download yt-dlp or FFmpeg.
    /// </summary>
    private static (YtDlpService Service, FakeProcessRunner Runner) Build(FakeProcessRunner runner)
        => (new YtDlpService(new ToolsManager(runner), runner, skipToolProvisioning: true), runner);

    private const string ValidInfoJson =
        """{"id":"dQw4w9WgXcQ","title":"Example","extractor_key":"Youtube","duration":212,"formats":[{"format_id":"18","url":"https://example.invalid/v.mp4","ext":"mp4","height":360,"vcodec":"avc1","acodec":"mp4a","filesize":1234}]}""";

    [Fact]
    public async Task GenericMp4WithoutCodecMetadataCanBeSelected()
    {
        const string json = """{"title":"Sample","formats":[{"format_id":"mp4","ext":"mp4","url":"https://example.invalid/sample.mp4"}]}""";
        var (service, _) = Build(new FakeProcessRunner().Enqueue(0, stdout: [json]));
        var info = await service.ExtractInfoAsync("https://example.invalid/sample.mp4");
        Assert.Equal("mp4", Assert.Single(info.CombinedFormats).FormatId);
    }

    [Fact]
    public async Task ExtractInfoAsync_UsesDefaultClientWithNode_ForYouTubeUrls()
    {
        var runner = new FakeProcessRunner().Enqueue(0, stdout: new[] { ValidInfoJson });
        var (service, _) = Build(runner);

        var info = await service.ExtractInfoAsync(SampleUrl);

        Assert.Null(info.ErrorMessage);
        Assert.Equal("Example", info.Title);
        Assert.Single(info.Formats);

        var args = runner.Invocations.Single().Arguments;
        Assert.DoesNotContain("player_client", args);
        Assert.Contains("--js-runtimes node", args);
    }

    [Fact]
    public async Task ExtractInfoAsync_EscalatesToNextUsableRung_WhenFirstFails()
    {
        var runner = new FakeProcessRunner()
            .Enqueue(1, stderr: new[] { "ERROR: unable to extract player data" })
            .Enqueue(0, stdout: new[] { ValidInfoJson });

        var (service, _) = Build(runner);
        var info = await service.ExtractInfoAsync(SampleUrl);

        Assert.Null(info.ErrorMessage);
        Assert.Equal(2, runner.Invocations.Count);
        Assert.DoesNotContain("player_client", runner.Invocations[0].Arguments);
        Assert.Contains("youtube:player_client=android_vr", runner.Invocations[1].Arguments);
    }

    [Fact]
    public async Task ExtractInfoAsync_NeverUsesPoTokenGatedRung_WhenCookiesAbsent()
    {
        // Every PO-token-free rung fails. SwiftGrab ships no PO token provider, so no
        // PO-token-gated rung may be attempted - it could only ever 403 the media request.
        var runner = new FakeProcessRunner();
        for (var i = 0; i < 4; i++)
            runner.Enqueue(1, stderr: new[] { "ERROR: unable to extract player data" });

        var (service, _) = Build(runner);
        var info = await service.ExtractInfoAsync(SampleUrl);

        Assert.NotNull(info.ErrorMessage);
        Assert.All(runner.Invocations, i => Assert.DoesNotContain("mweb", i.Arguments));
        Assert.All(runner.Invocations, i => Assert.DoesNotContain("player_client=ios", i.Arguments));
    }

    [Fact]
    public async Task ExtractInfoAsync_DoesNotEmitInsecureFlag_ByDefault()
    {
        var runner = new FakeProcessRunner().Enqueue(0, stdout: new[] { ValidInfoJson });
        var (service, _) = Build(runner);

        await service.ExtractInfoAsync(SampleUrl);

        Assert.DoesNotContain("--no-check-certificates", runner.Invocations.Single().Arguments);
    }

    [Fact]
    public async Task ExtractInfoAsync_StopsImmediately_OnInvalidArguments()
    {
        // Exit code 2 means yt-dlp rejected our argv. Escalating clients cannot help.
        var runner = new FakeProcessRunner()
            .Enqueue(2, stderr: new[] { "ERROR: unrecognized arguments" })
            .Enqueue(0, stdout: new[] { ValidInfoJson });

        var (service, _) = Build(runner);
        var info = await service.ExtractInfoAsync(SampleUrl);

        Assert.Single(runner.Invocations);
        Assert.NotNull(info.ErrorMessage);
    }

    [Fact]
    public async Task ExtractInfoAsync_ReportsPrivateVideo_AfterAvailableClients()
    {
        // Default client plus the two available fallback profiles.
        var runner = new FakeProcessRunner();
        for (var i = 0; i < 4; i++)
            runner.Enqueue(1, stderr: new[] { "ERROR: Private video. Sign in if you've been granted access" });

        var (service, _) = Build(runner);
        var info = await service.ExtractInfoAsync(SampleUrl);

        Assert.Contains("private", info.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3, runner.Invocations.Count);
    }

    [Fact]
    public async Task ExtractInfoAsync_SkipsPlayerClient_ForNonYouTubeUrls()
    {
        var runner = new FakeProcessRunner().Enqueue(0, stdout: new[]
        {
            """{"id":"x","title":"Other","extractor_key":"Generic","formats":[{"format_id":"1","url":"https://e.invalid/a.mp4","ext":"mp4"}]}"""
        });
        var (service, _) = Build(runner);

        var info = await service.ExtractInfoAsync("https://example.com/video.mp4");

        Assert.Null(info.ErrorMessage);
        // --extractor-args youtube:player_client is meaningless for non-YouTube sites.
        Assert.DoesNotContain("player_client", runner.Invocations.Single().Arguments);
    }

    [Fact]
    public async Task ExtractInfoAsync_HandlesMalformedJson_WithoutThrowing()
    {
        var runner = new FakeProcessRunner();
        runner.Enqueue(0, stdout: new[] { "{not json" });
        runner.Enqueue(1, stderr: new[] { "ERROR: something else" });

        var (service, _) = Build(runner);
        var info = await service.ExtractInfoAsync(SampleUrl);

        Assert.NotNull(info.ErrorMessage);
    }

    [Fact]
    public async Task DownloadAsync_UsesFallbackWhenDefaultClientFails()
    {
        var runner = new FakeProcessRunner();
        // Rung 0 is refused with a bot check; rung 1 then succeeds by writing a real file.
        var target = Path.Combine(_tempDir, "clip");
        File.WriteAllText(target + ".mp4", "not-really-a-video-but-non-empty");

        runner.Enqueue(1, stderr: new[] { "ERROR: Sign in to confirm you're not a bot" });
        runner.Enqueue(0);

        var (service, _) = Build(runner);
        var result = await service.DownloadAsync(SampleUrl, target + ".mp4");

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, runner.Invocations.Count);
        Assert.Contains("youtube:player_client=android_vr", runner.Invocations[1].Arguments);
    }

    [Fact]
    public async Task DownloadAsync_DoesNotBackOffForPrivateVideo()
    {
        // Regression guard for the old 'exitCode==1 && isYouTubeUrl always retries' rule,
        // which made a private video burn every retry with exponential backoff.
        var runner = new FakeProcessRunner();
        for (var i = 0; i < 6; i++)
            runner.Enqueue(1, stderr: new[] { "ERROR: Private video. Sign in if you've been granted access" });

        var (service, _) = Build(runner);
        var result = await service.DownloadAsync(SampleUrl, Path.Combine(_tempDir, "x.mp4"));

        Assert.False(result.Success);
        Assert.Contains("private", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Try the default client and two available profiles once each.
        Assert.Equal(3, runner.Invocations.Count);
    }

    [Fact]
    public async Task DownloadAsync_RaisesDownloadFailed_OnFailure()
    {
        var runner = new FakeProcessRunner();
        for (var i = 0; i < 4; i++)
            runner.Enqueue(1, stderr: new[] { "ERROR: Video unavailable" });

        var (service, _) = Build(runner);

        YtDlpFailure? captured = null;
        service.DownloadFailed += (_, f) => captured = f;

        await service.DownloadAsync(SampleUrl, Path.Combine(_tempDir, "y.mp4"));

        Assert.NotNull(captured);
        Assert.Equal(YtDlpFailureKind.UnavailableVideo, captured!.Kind);
    }

    [Fact]
    public async Task DownloadAsync_OmitsNoCheckCertificates()
    {
        var runner = new FakeProcessRunner();
        for (var i = 0; i < 4; i++)
            runner.Enqueue(1, stderr: new[] { "ERROR: Video unavailable" });

        var (service, _) = Build(runner);
        await service.DownloadAsync(SampleUrl, Path.Combine(_tempDir, "z.mp4"));

        Assert.All(runner.Invocations, i => Assert.DoesNotContain("--no-check-certificates", i.Arguments));
    }

    [Fact]
    public async Task DownloadAsync_Fails_WhenOutputFileMissing()
    {
        var runner = new FakeProcessRunner().Enqueue(0);

        var (service, _) = Build(runner);
        var result = await service.DownloadAsync(SampleUrl, Path.Combine(_tempDir, "never-written.mp4"));

        Assert.False(result.Success);
        Assert.True(result.OutputValidationFailed);
    }
}
