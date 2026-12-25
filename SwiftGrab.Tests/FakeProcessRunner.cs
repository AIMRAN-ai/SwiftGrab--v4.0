using System;
using System.Collections.Generic;
using System.Diagnostics;
using SwiftGrab.Services;
using Xunit;

namespace SwiftGrab.Tests;

/// <summary>
/// Test double for <see cref="IProcessRunner"/> that replays scripted results
/// instead of spawning real binaries.
/// </summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    private readonly Queue<ProcessRunResult> _scripted = new();

    /// <summary>Every argument string this runner was asked to run, in order.</summary>
    public List<ProcessStartInfo> Invocations { get; } = new();

    /// <summary>
    /// Returned once the script is exhausted. Defaults to a NON-ZERO exit so an
    /// under-scripted test fails loudly instead of silently "succeeding".
    /// </summary>
    public ProcessRunResult Fallback { get; set; } =
        new(1, Array.Empty<string>(), new[] { "ERROR: fake process script exhausted" });

    /// <summary>When set, the next call throws this instead of returning.</summary>
    public Exception? NextThrows { get; set; }

    public FakeProcessRunner Enqueue(int exitCode, IEnumerable<string>? stdout = null, IEnumerable<string>? stderr = null)
    {
        _scripted.Enqueue(new ProcessRunResult(
            exitCode,
            stdout?.ToList() ?? new List<string>(),
            stderr?.ToList() ?? new List<string>()));
        return this;
    }

    public Task<ProcessRunResult> RunAsync(
        ProcessStartInfo startInfo,
        Action<string>? onStdOutLine = null,
        Action<string>? onStdErrLine = null,
        int? timeoutSeconds = null,
        CancellationToken cancellationToken = default)
    {
        Invocations.Add(startInfo);

        if (NextThrows is not null)
        {
            var ex = NextThrows;
            NextThrows = null;
            return Task.FromException<ProcessRunResult>(ex);
        }

        var result = _scripted.Count > 0 ? _scripted.Dequeue() : Fallback;

        foreach (var line in result.StdOut)
            onStdOutLine?.Invoke(line);
        foreach (var line in result.StdErr)
            onStdErrLine?.Invoke(line);

        return Task.FromResult(result);
    }
}