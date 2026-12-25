using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services;

/// <summary>
/// Exit codes emitted by yt-dlp.
/// </summary>
/// <remarks>
/// These are the ONLY values yt-dlp returns. SwiftGrab previously invented a mapping
/// that assigned meanings to codes 3, 4 and 5, which yt-dlp never produces.
/// Reference: yt-dlp <c>yt_dlp/__init__.py</c> and <c>yt_dlp/YoutubeDL.py</c>.
/// </remarks>
public static class YtDlpExitCode
{
    /// <summary>Success.</summary>
    public const int Success = 0;

    /// <summary>
    /// Generic failure. Covers DownloadError, CookieLoadError, UnsafeExecExpansionError
    /// and any per-item report_error under --ignore-errors. The real cause is in stderr,
    /// so this code alone carries no information - always classify from stderr.
    /// </summary>
    public const int GenericFailure = 1;

    /// <summary>Option parsing / launch failure. Indicates a bug in the arguments we built.</summary>
    public const int InvalidArguments = 2;

    /// <summary>The updater (-U) crashed.</summary>
    public const int UpdaterFailure = 100;

    /// <summary>Download cancelled (--max-downloads / --break-on-existing / match filter).</summary>
    public const int Cancelled = 101;
}

/// <summary>
/// Default <see cref="IProcessRunner"/> backed by <see cref="Process"/>.
/// </summary>
/// <remarks>
/// IMPORTANT: callers must never await process exit before draining the redirected
/// streams. A process that writes more than the pipe buffer (~4 KB) blocks on write
/// and will never exit, so "wait for exit, then read" deadlocks. This implementation
/// always begins async reads before awaiting exit.
/// </remarks>
public sealed class ProcessRunner : IProcessRunner
{
    /// <summary>Shared stateless instance.</summary>
    public static readonly ProcessRunner Default = new();

    public async Task<ProcessRunResult> RunAsync(
        ProcessStartInfo startInfo,
        Action<string>? onStdOutLine = null,
        Action<string>? onStdErrLine = null,
        int? timeoutSeconds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(startInfo);

        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.CreateNoWindow = true;

        using var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        var stdout = new List<string>();
        var stderr = new List<string>();

        var stdoutTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stdoutTcs.TrySetResult();
                return;
            }

            stdout.Add(e.Data);
            onStdOutLine?.Invoke(e.Data);
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                stderrTcs.TrySetResult();
                return;
            }

            stderr.Add(e.Data);
            onStdErrLine?.Invoke(e.Data);
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process: {startInfo.FileName}");
        }

        // Drain both pipes BEFORE awaiting exit. Reversing this order deadlocks once the
        // child fills the OS pipe buffer, because it blocks in write() and never exits.
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var sw = Stopwatch.StartNew();

        using var timeoutCts = timeoutSeconds.HasValue
            ? new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds.Value))
            : null;
        using var linkedCts = timeoutCts is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;

        // The await must observe the *linked* token. Awaiting a task built from the caller's
        // token alone means the timeout never cancels the wait and the process can hang forever.
        var waitToken = linkedCts?.Token ?? cancellationToken;

        try
        {
            await process.WaitForExitAsync(waitToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            sw.Stop();
            throw new TimeoutException($"Process '{startInfo.FileName}' timed out after {timeoutSeconds} seconds.");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        finally
        {
            sw.Stop();
        }

        // Wait for the readers to observe stream close so no trailing lines are lost.
        await Task.WhenAll(stdoutTcs.Task, stderrTcs.Task).ConfigureAwait(false);

        return new ProcessRunResult(
            process.ExitCode,
            stdout,
            stderr,
            sw.ElapsedMilliseconds);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Cleanup failures must never mask the original cancellation/timeout.
        }
    }
}