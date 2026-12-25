using System.Collections.Generic;
using SwiftGrab.Services;
using SwiftGrab.Services.VideoDownload;
using Xunit;

namespace SwiftGrab.Tests;

/// <summary>
/// Locks down failure classification against yt-dlp's REAL exit codes.
/// </summary>
/// <remarks>
/// Regression guard: SwiftGrab's previous DetermineFailureReason mapped 2 to
/// "timeout_or_abort", 3 to "auth_required", 4 to "network_error", 5 to
/// "format_not_found" and 100 to "merge_failed". yt-dlp never emits 3, 4 or 5,
/// 2 means option-parsing failure, and 100 means the updater crashed.
/// </remarks>
public class YtDlpErrorClassifierTests
{
    [Fact]
    public void ExitCodeZero_IsSuccess()
    {
        var failure = YtDlpErrorClassifier.Classify(YtDlpExitCode.Success, new[] { "irrelevant" });

        Assert.Equal(YtDlpFailureKind.None, failure.Kind);
        Assert.False(failure.ShouldRetry);
    }

    [Fact]
    public void ExitCodeTwo_MeansInvalidArguments_NotTimeout()
    {
        var failure = YtDlpErrorClassifier.Classify(YtDlpExitCode.InvalidArguments, new[] { "unrecognized arguments: --bogus" });

        Assert.Equal(YtDlpFailureKind.InvalidArguments, failure.Kind);
        Assert.False(failure.ShouldRetry);
        Assert.False(failure.ShouldEscalateClient);
    }

    [Fact]
    public void ExitCodeHundred_MeansUpdaterFailure_NotMergeFailure()
    {
        var failure = YtDlpErrorClassifier.Classify(YtDlpExitCode.UpdaterFailure, Array.Empty<string>());

        Assert.Equal(YtDlpFailureKind.ToolUnavailable, failure.Kind);
    }

    [Fact]
    public void ExitCodeOneHundredOne_IsCancelled()
    {
        var failure = YtDlpErrorClassifier.Classify(YtDlpExitCode.Cancelled, Array.Empty<string>());

        Assert.Equal(YtDlpFailureKind.Cancelled, failure.Kind);
        Assert.False(failure.ShouldRetry);
    }

    [Fact]
    public void StderrPrivateVideo_IsNotRetried()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: [youtube] abc: Private video. Sign in if you've been granted access" });

        Assert.Equal(YtDlpFailureKind.PrivateVideo, failure.Kind);
        Assert.False(failure.ShouldRetry);
    }

    [Fact]
    public void StderrSignInToConfirmNotABot_IsRetriedAndEscalates()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: Sign in to confirm you're not a bot. Use --cookies-from-browser or --cookies." });

        Assert.Equal(YtDlpFailureKind.BotCheck, failure.Kind);
        Assert.True(failure.ShouldRetry);
        Assert.True(failure.ShouldEscalateClient);
    }

    [Fact]
    public void StderrAgeRestricted_IsAuthenticationRequired_NotRetried()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: Sign in to confirm your age. This video may be inappropriate for some users." });

        Assert.Equal(YtDlpFailureKind.AuthenticationRequired, failure.Kind);
        Assert.False(failure.ShouldRetry);
        Assert.True(failure.ShouldEscalateClient);
    }

    [Fact]
    public void StderrHttp429_IsRateLimitedAndRetried()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: unable to download video data: HTTP Error 429: Too Many Requests." });

        Assert.Equal(YtDlpFailureKind.RateLimited, failure.Kind);
        Assert.True(failure.ShouldRetry);
        Assert.False(failure.ShouldEscalateClient);
    }

    [Fact]
    public void StderrTimeout_IsTransientAndRetried()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: unable to download video data: <urlopen error timed out>" });

        Assert.Equal(YtDlpFailureKind.NetworkTransient, failure.Kind);
        Assert.True(failure.ShouldRetry);
    }

    [Fact]
    public void StderrPoToken_IsEscalationNotRetry()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: [youtube] abc: nsig extraction failed: Some formats may be missing" });

        Assert.Equal(YtDlpFailureKind.PoTokenRequired, failure.Kind);
        Assert.False(failure.ShouldRetry);
        Assert.True(failure.ShouldEscalateClient);
    }

    [Fact]
    public void StderrGeoBlocked_IsNotRetried()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: [youtube] abc: The uploader has not made this video available in your country" });

        Assert.Equal(YtDlpFailureKind.GeoBlocked, failure.Kind);
        Assert.False(failure.ShouldRetry);
    }

    [Fact]
    public void StderrFormatUnavailable_IsNotRetried()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: Requested format is not available for this video" });

        Assert.Equal(YtDlpFailureKind.FormatUnavailable, failure.Kind);
        Assert.False(failure.ShouldRetry);
    }

    [Fact]
    public void StderrNoSpaceLeft_IsDiskFull()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: unable to write data: [Errno 28] No space left on device" });

        Assert.Equal(YtDlpFailureKind.DiskFull, failure.Kind);
    }

    [Fact]
    public void UnknownGenericFailure_IsNotRetried()
    {
        // Guards the old bug where exitCode==1 on a YouTube URL always retried, so a
        // private/deleted video burned every retry with exponential backoff.
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "ERROR: something nobody has seen before" });

        Assert.Equal(YtDlpFailureKind.Unknown, failure.Kind);
        Assert.False(failure.ShouldRetry);
    }

    [Fact]
    public void WarningsAreNotReportedAsTheFailureMessage()
    {
        var failure = YtDlpErrorClassifier.Classify(
            YtDlpExitCode.GenericFailure,
            new[] { "WARNING: [youtube] falling back to generic extractor", "ERROR: actual problem" });

        Assert.Equal("ERROR: actual problem", failure.Message);
    }

    [Fact]
    public void NullStderr_IsHandled()
    {
        var failure = YtDlpErrorClassifier.Classify(YtDlpExitCode.GenericFailure, null);

        Assert.Equal(YtDlpFailureKind.Unknown, failure.Kind);
        Assert.False(string.IsNullOrWhiteSpace(failure.Message));
    }

    [Fact]
    public void Describe_ProducesNonEmptyMessage_ForEveryFailureKind()
    {
        foreach (var kind in System.Enum.GetValues<YtDlpFailureKind>())
        {
            var failure = YtDlpErrorClassifier.Describe(kind);
            Assert.False(string.IsNullOrWhiteSpace(failure.Message),
                $"Kind {kind} produced an empty message.");
        }
    }
}