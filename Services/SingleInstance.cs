using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SwiftGrab.Services;

/// <summary>Keeps one SwiftGrab per user session and hands later launches to it.</summary>
internal sealed class SingleInstance : IDisposable
{
    // The installer looks for this name to know whether SwiftGrab is running.
    private const string MutexName = "SwiftGrab_SingleInstance_A1B2C3D4";
    private static readonly string DefaultPipe = $"SwiftGrab.{Environment.UserName}.{Process.GetCurrentProcess().SessionId}";

    /// <summary>Receives the arguments of later launches. An empty list means "show the window".</summary>
    public static Action<string[]>? Activated { get; set; }

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, string pipe)
    {
        _mutex = mutex;
        _ = Task.Run(() => ListenAsync(pipe, _stop.Token));
    }

    /// <returns>The claim when this process is the application, or null when a running copy took the arguments.</returns>
    public static SingleInstance? Claim(string[] args, string mutexName = MutexName, string? pipe = null)
    {
        pipe ??= DefaultPipe;
        var mutex = new Mutex(false, mutexName);
        // The running copy may be starting or closing, so try both roles for a while.
        for (var attempt = 0; ; attempt++)
        {
            bool owned;
            try { owned = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { owned = true; }
            if (owned) return new SingleInstance(mutex, pipe);
            if (TrySend(args, pipe))
            {
                mutex.Dispose();
                return null;
            }
            // A copy that does not answer for 15 seconds is hung. Start anyway rather than do nothing.
            if (attempt >= 15) return new SingleInstance(mutex, pipe);
            Thread.Sleep(500);
        }
    }

    public static bool IsRunning()
    {
        if (!Mutex.TryOpenExisting(MutexName, out var mutex)) return false;
        mutex.Dispose();
        return true;
    }

    /// <summary>Starts SwiftGrab independently of this process.</summary>
    public static bool StartApplication()
    {
        if (IsRunning()) return true;
        // The shell starts it without this process's handles, so the browser does not wait for SwiftGrab to close.
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory
        });
        return process != null;
    }

    private static bool TrySend(string[] args, string pipe)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(500);
            // Windows lets only the foreground process pass on the right to come to the front.
            if (GetNamedPipeServerProcessId(client.SafePipeHandle, out var server)) AllowSetForegroundWindow(server);
            JsonSerializer.Serialize(client, args);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }

    private static async Task ListenAsync(string pipe, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(pipe, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                if (await JsonSerializer.DeserializeAsync<string[]>(server, cancellationToken: limit.Token).ConfigureAwait(false) is { } args)
                {
                    // A launch can arrive before the first window is ready.
                    for (var i = 0; Activated == null && i < 100; i++) await Task.Delay(100, token).ConfigureAwait(false);
                    Activated?.Invoke(args);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Debug.WriteLine($"Activation failed: {ex.Message}");
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { /* Not the owner. */ }
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(SafeHandle pipe, out uint processId);
}
