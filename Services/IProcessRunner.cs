using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services;

/// <summary>
/// Result of a completed process execution.
/// </summary>
/// <param name="ExitCode">Process exit code. See <see cref="YtDlpExitCode"/> for yt-dlp meanings.</param>
/// <param name="StdOut">Captured standard output lines, in order.</param>
/// <param name="StdErr">Captured standard error lines, in order.</param>
/// <param name="ElapsedMilliseconds">Wall-clock duration of the process.</param>
public sealed record ProcessRunResult(
    int ExitCode,
    IReadOnlyList<string> StdOut,
    IReadOnlyList<string> StdErr,
    long ElapsedMilliseconds = 0);

/// <summary>
/// Abstraction over process execution so that callers depending on external tools
/// (yt-dlp, ffmpeg) can be unit tested without spawning real binaries.
/// </summary>
public interface IProcessRunner
{
    /// <summary>
    /// Runs a process, capturing stdout/stderr line-by-line, with an optional timeout.
    /// </summary>
    /// <param name="startInfo">Process configuration. Mutated to redirect both output streams.</param>
    /// <param name="onStdOutLine">Invoked for each stdout line. May be invoked on a non-UI thread.</param>
    /// <param name="onStdErrLine">Invoked for each stderr line. May be invoked on a non-UI thread.</param>
    /// <param name="timeoutSeconds">Optional hard timeout. Null means no timeout.</param>
    /// <param name="cancellationToken">Cancellation token; cancels the process tree.</param>
    /// <exception cref="TimeoutException">Thrown when <paramref name="timeoutSeconds"/> elapses.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> fires.</exception>
    Task<ProcessRunResult> RunAsync(
        ProcessStartInfo startInfo,
        Action<string>? onStdOutLine = null,
        Action<string>? onStdErrLine = null,
        int? timeoutSeconds = null,
        CancellationToken cancellationToken = default);
}