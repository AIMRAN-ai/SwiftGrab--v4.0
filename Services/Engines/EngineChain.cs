using System.IO;
using System.Net;
using System.Net.Http;

namespace SwiftGrab.Services.Engines;

/// <summary>The server sent an HTML page where a file was expected.</summary>
public sealed class WebPageException(string message) : Exception(message);

/// <summary>A failure that every engine would hit, so switching engines cannot help.</summary>
public sealed class FinalDownloadException(string message) : Exception(message);

/// <summary>One way of completing a download.</summary>
internal sealed record DownloadEngine(string Name, Func<CancellationToken, Task> RunAsync);

/// <summary>
/// Runs engines one at a time. A failed engine has fully stopped before the next one starts,
/// so two engines never write for the same job.
/// </summary>
internal static class EngineChain
{
    /// <param name="startWith">Engine to begin with when a paused job resumes; unknown names start at the top.</param>
    /// <param name="onStart">Receives the engine name and, after a failure, the reason for the switch.</param>
    public static async Task RunAsync(
        IReadOnlyList<DownloadEngine> engines,
        string? startWith,
        Action<string, string?> onStart,
        CancellationToken token)
    {
        if (engines.Count == 0) throw new InvalidOperationException("No download engine is available.");

        var first = 0;
        for (var i = 0; i < engines.Count; i++)
            if (engines[i].Name == startWith) first = i;

        var failures = new List<(string Name, Exception Error)>();
        // A resumed job starts at its last engine but still gets the earlier ones afterwards.
        foreach (var engine in engines.Skip(first).Concat(engines.Take(first)))
        {
            token.ThrowIfCancellationRequested();
            onStart(engine.Name, failures.Count == 0 ? null : $"{failures[^1].Name}: {failures[^1].Error.Message}");
            try
            {
                await engine.RunAsync(token).ConfigureAwait(false);
                return;
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                throw new OperationCanceledException(token);
            }
            catch (Exception ex) when (!IsFinal(ex))
            {
                failures.Add((engine.Name, ex));
            }
        }

        if (failures.Count == 1)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failures[0].Error).Throw();
        throw new InvalidOperationException(
            $"{failures[0].Error.Message} (also tried: {string.Join(", ", failures.Skip(1).Select(f => f.Name))})",
            new AggregateException(failures.Select(f => f.Error)));
    }

    internal static bool IsFinal(Exception error) => error switch
    {
        FinalDownloadException or WebPageException or UnauthorizedAccessException => true,
        HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Unauthorized } => true,
        // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
        IOException io => (io.HResult & 0xFFFF) is 0x70 or 0x27 ||
            io.Message.Contains("disk space", StringComparison.OrdinalIgnoreCase),
        _ => false
    };
}
