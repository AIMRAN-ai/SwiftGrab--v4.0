using System;
using System.Collections.Generic;
using System.Linq;
using SwiftGrab.Services.VideoDownload;
using Xunit;

namespace SwiftGrab.Tests;

/// <summary>
/// Locks down the argument builder. The single most important property under test is that
/// <c>--no-check-certificates</c> never appears unless explicitly opted into.
/// </summary>
public class YtDlpArgumentsTests
{
    private static YtDlpInvocation Base => new()
    {
        Url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
        FormatSelector = "bestvideo+bestaudio/best",
        OutputPathWithoutExtension = @"C:\Videos\clip"
    };

    [Fact]
    public void Build_OmitsNoCheckCertificatesByDefault()
    {
        var args = YtDlpArguments.Build(Base with { AllowInsecureCertificates = false });

        Assert.DoesNotContain("--no-check-certificates", args);
    }

    [Fact]
    public void Build_IncludesNoCheckCertificatesOnlyWhenExplicitlyAllowed()
    {
        var args = YtDlpArguments.Build(Base with { AllowInsecureCertificates = true });

        Assert.Contains("--no-check-certificates", args);
    }

    [Fact]
    public void Build_AddsExtractorArgs_WhenPlayerClientSupplied()
    {
        var args = YtDlpArguments.Build(Base with { PlayerClient = "android_vr" });

        Assert.Contains("--extractor-args", args);
        Assert.Contains("youtube:player_client=android_vr", args);
    }

    [Fact]
    public void Build_OmitsExtractorArgs_WhenPlayerClientNull()
    {
        var args = YtDlpArguments.Build(Base with { PlayerClient = null });

        Assert.DoesNotContain("--extractor-args", args);
        Assert.DoesNotContain("player_client", args);
    }

    [Fact]
    public void Build_DisablesPlaylistByDefault()
    {
        Assert.Contains("--no-playlist", YtDlpArguments.Build(Base));

        Assert.DoesNotContain("--no-playlist",
            YtDlpArguments.Build(Base with { AllowPlaylist = true }));
    }

    [Fact]
    public void Build_DoesNotSetYtDlpRetries_RetryPolicyBelongsToCaller()
    {
        // Regression guard: previously --retries 10 combined with a 4-iteration caller
        // loop produced up to 44 attempts on an permanently broken URL.
        var args = YtDlpArguments.Build(Base);

        Assert.DoesNotContain("--retries", args);
        Assert.DoesNotContain("--fragment-retries", args);
    }

    [Fact]
    public void Build_PairsMergeOutputFormatWithRemuxVideo_WhenFFmpegAvailable()
    {
        // --merge-output-format alone picks the container but does not convert VP9/AV1
        // streams, yielding unplayable MP4. This mirrors yt-dlp's own "-t mp4" preset.
        var args = YtDlpArguments.Build(Base with { FFmpegDirectory = @"C:\Program Files\Tools" });

        Assert.Contains("--merge-output-format mp4", args);
        Assert.Contains("--remux-video mp4", args);
        // The path has a space, so it must be quoted.
        Assert.Contains(@"--ffmpeg-location ""C:\Program Files\Tools""", args);
    }

    [Fact]
    public void Build_OmitsFfmpegArgs_WhenFFmpegUnavailable()
    {
        var args = YtDlpArguments.Build(Base with { FFmpegDirectory = null });

        Assert.DoesNotContain("--ffmpeg-location", args);
        Assert.DoesNotContain("--merge-output-format", args);
    }

    [Fact]
    public void Build_QuotesOutputPathContainingSpaces()
    {
        var args = YtDlpArguments.Build(Base with
        {
            OutputPathWithoutExtension = @"C:\My Videos\Some Clip"
        });

        Assert.Contains(@"-o ""C:\My Videos\Some Clip.%(ext)s""", args);
    }

    [Fact]
    public void Build_AlwaysAppendsUrlLast()
    {
        var args = YtDlpArguments.Build(Base);
        var last = args.Split(' ', StringSplitOptions.RemoveEmptyEntries).Last();

        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", last);
    }

    [Theory]
    [InlineData("chrome", "chrome")]
    [InlineData("Chrome", "chrome")]
    [InlineData("  EDGE  ", "edge")]
    public void BuildCookieArg_LowercasesAndTrimsBrowser(string input, string expected)
    {
        var arg = YtDlpArguments.BuildCookieArg(Base with { CookieBrowser = input });

        Assert.Equal(expected, arg);
    }

    [Fact]
    public void BuildCookieArg_AppendsProfile_WhenProvided()
    {
        var arg = YtDlpArguments.BuildCookieArg(Base with
        {
            CookieBrowser = "firefox",
            CookieProfile = "default-release"
        });

        Assert.Equal("firefox:default-release", arg);
    }

    [Fact]
    public void BuildCookieArg_ReturnsNull_WhenNoBrowser()
    {
        Assert.Null(YtDlpArguments.BuildCookieArg(Base with { CookieBrowser = null }));
        Assert.Null(YtDlpArguments.BuildCookieArg(Base with { CookieBrowser = "   " }));
    }

    [Fact]
    public void BuildCookieArg_ReturnsNull_ForUnsupportedBrowser()
    {
        Assert.Null(YtDlpArguments.BuildCookieArg(Base with { CookieBrowser = "netscape" }));
    }

    [Theory]
    [InlineData("brave", true)]
    [InlineData("chrome", true)]
    [InlineData("chromium", true)]
    [InlineData("edge", true)]
    [InlineData("firefox", true)]
    [InlineData("opera", true)]
    [InlineData("safari", true)]
    [InlineData("vivaldi", true)]
    [InlineData("whale", true)]
    [InlineData("netscape", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSupportedBrowser_MatchesYtDlpSupportedSet(string? browser, bool expected)
    {
        Assert.Equal(expected, YtDlpArguments.IsSupportedBrowser(browser));
    }

    [Fact]
    public void Quote_DoublesTrailingBackslash_WhenQuotingRequired()
    {
        // A single trailing backslash would escape the closing quote and corrupt argv.
        // The space is what makes quoting necessary in the first place.
        Assert.Equal(@"""C:\my path\\""", YtDlpArguments.Quote(@"C:\my path\"));
    }

    [Fact]
    public void Quote_LeavesBackslashOnlyTokenUnquoted_WhenNoSpecialChars()
    {
        // Nothing here needs quoting, so the backslash is passed through verbatim.
        Assert.Equal(@"C:\path\", YtDlpArguments.Quote(@"C:\path\"));
    }

    [Fact]
    public void Quote_EscapesEmbeddedQuote()
    {
        Assert.Equal(@"""a\""b""", YtDlpArguments.Quote("a\"b"));
    }

    [Fact]
    public void Quote_LeavesSimpleTokenUnquoted()
    {
        Assert.Equal("best", YtDlpArguments.Quote("best"));
    }

    [Fact]
    public void Quote_QuotesWhitespaceBearingToken()
    {
        Assert.Equal(@"""two words""", YtDlpArguments.Quote("two words"));
    }

    [Fact]
    public void Build_Throws_WhenUrlMissing()
    {
        Assert.Throws<ArgumentException>(() => YtDlpArguments.Build(Base with { Url = "  " }));
    }

    [Fact]
    public void Build_Throws_WhenFormatSelectorMissing()
    {
        Assert.Throws<ArgumentException>(() => YtDlpArguments.Build(Base with { FormatSelector = "" }));
    }
}