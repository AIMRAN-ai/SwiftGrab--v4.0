using SwiftGrab.Models;
using System;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Runs a lightweight local HTTP server on 127.0.0.1:19615 that acts as the persistent
    /// communication bridge between the browser extension and the SwiftGrab application.
    /// This replaces flaky native messaging with a reliable always-on connection.
    /// </summary>
    public sealed class NativeHostBridgeService : IDisposable
    {
        internal const string ExtensionOrigin = "chrome-extension://cakidiboildoikbmbfhkchkkepicbdna";
        internal Func<BrowserJob, bool>? Accept { get; set; }
        internal Func<object>? Recent { get; set; }
        internal string ListenPrefix { get; init; } = "http://127.0.0.1:19615/";

        private HttpListener? _listener;
        private CancellationTokenSource? _cts;
        private Task? _listenTask;
        private bool _disposed;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true
        };


        /// <summary>
        /// Raised when the extension requests the app window to be shown.
        /// </summary>
        public event EventHandler? OpenAppRequested;

        /// <summary>
        /// Raised when the extension requests the history view.
        /// </summary>
        public event EventHandler? OpenHistoryRequested;

        /// <summary>
        /// Delegate that returns the current number of active downloads.
        /// </summary>
        public Func<int>? GetActiveDownloadCount { get; set; }

        /// <summary>
        /// Delegate that returns the current number of completed downloads.
        /// </summary>
        public Func<int>? GetCompletedDownloadCount { get; set; }

        /// <summary>
        /// Whether the bridge is currently listening for requests.
        /// </summary>
        public bool IsRunning => _listener?.IsListening == true;

        /// <summary>
        /// Starts the HTTP bridge listener in the background.
        /// </summary>
        public void Start()
        {
            if (_disposed) return;
            if (_listener?.IsListening == true) return;

            _cts = new CancellationTokenSource();

            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add(ListenPrefix);
                _listener.Start();

                var token = _cts.Token;
                _listenTask = Task.Run(() => ListenLoopAsync(token));
                Debug.WriteLine($"NativeHostBridge: Listening on {ListenPrefix}");
            }
            catch (HttpListenerException ex)
            {
                Debug.WriteLine($"NativeHostBridge: Failed to start listener: {ex.Message}");

                // Port may be in use — try to continue without the bridge
                _listener?.Close();
                _listener = null;
            }
        }

        /// <summary>
        /// Stops the HTTP bridge listener.
        /// </summary>
        public async Task StopAsync()
        {
            _cts?.Cancel();

            try
            {
                _listener?.Stop();
            }
            catch (ObjectDisposedException) { }

            if (_listenTask is not null)
            {
                try
                {
                    await _listenTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
            }

            _listener?.Close();
            _listener = null;
            Debug.WriteLine("NativeHostBridge: Stopped");
        }

        private async Task ListenLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _listener?.IsListening == true)
            {
                try
                {
                    var context = await _listener.GetContextAsync().ConfigureAwait(false);

                    // Handle each request on the thread pool — don't block the accept loop
                    _ = Task.Run(() => HandleRequestAsync(context), CancellationToken.None);
                }
                catch (HttpListenerException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"NativeHostBridge: Accept error: {ex.Message}");
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;

            if (request.Headers["Origin"] != ExtensionOrigin || request.UserHostName != new Uri(ListenPrefix).Authority)
            {
                response.StatusCode = 403;
                response.Close();
                return;
            }
            response.AddHeader("Access-Control-Allow-Origin", ExtensionOrigin);
            response.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
            response.AddHeader("Access-Control-Allow-Headers", "Content-Type");
            response.ContentType = "application/json; charset=utf-8";

            try
            {
                // Handle preflight
                if (request.HttpMethod == "OPTIONS")
                {
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }

                if (request.HttpMethod != "POST" || request.ContentLength64 is < 0 or > 65536 ||
                    request.ContentType?.Split(';')[0] != "application/json")
                {
                    response.StatusCode = 400;
                    return;
                }
                var bridge = AIBridgeOrchestrator.Instance;
                if (!bridge.CheckRateLimit())
                {
                    var throttleJson = JsonSerializer.Serialize(
                        new { status = "throttled", message = "Too many requests" }, JsonOptions);
                    var throttleBytes = Encoding.UTF8.GetBytes(throttleJson);
                    response.StatusCode = 429;
                    response.ContentLength64 = throttleBytes.Length;
                    await response.OutputStream.WriteAsync(throttleBytes).ConfigureAwait(false);
                    return;
                }

                string path = request.Url?.AbsolutePath?.TrimEnd('/') ?? "";
                string body = "";

                if (request.HasEntityBody)
                {
                    using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
                    body = await reader.ReadToEndAsync().ConfigureAwait(false);
                }

                object result = path switch
                {
                    "/api/ping" => HandlePing(),
                    "/api/download" => HandleJob(body, false),
                    "/api/video" => HandleJob(body, true),
                    "/api/open" or "/api/openApp" => HandleOpenApp(),
                    "/api/history" or "/api/openHistory" => HandleOpenHistory(),
                    "/api/status" => HandleStatus(),
                    "/api/recentDownloads" => Recent?.Invoke() ?? new { status = "ok", downloads = Array.Empty<object>() },
                    "/api/iconStyle" => HandleIconStyle(),
                    "/api/telemetry" => HandleTelemetry(),
                    _ => new { status = "error", message = "Unknown endpoint" }
                };

                var json = JsonSerializer.Serialize(result, JsonOptions);
                var bytes = Encoding.UTF8.GetBytes(json);

                response.StatusCode = 200;
                response.ContentLength64 = bytes.Length;
                await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"NativeHostBridge: Request error: {ex.Message}");
                try
                {
                    var errorJson = JsonSerializer.Serialize(new { status = "error", message = ex.Message }, JsonOptions);
                    var errorBytes = Encoding.UTF8.GetBytes(errorJson);
                    response.StatusCode = 500;
                    response.ContentLength64 = errorBytes.Length;
                    await response.OutputStream.WriteAsync(errorBytes).ConfigureAwait(false);
                }
                catch { }
            }
            finally
            {
                try { response.Close(); } catch { }
            }
        }

        private object HandlePing()
        {
            // Record heartbeat for AI connection tracking
            AIBridgeOrchestrator.Instance.RecordPing(true, 0);
            SwiftGrabAIEngine.Instance.RecordExtensionHeartbeat();

            var telemetry = AIBridgeOrchestrator.Instance.GetTelemetryForExtension();

            return new
            {
                status = "ok",
                app = "SwiftGrab",
                version = "4.0",
                activeDownloads = GetActiveDownloadCount?.Invoke() ?? 0,
                completedDownloads = GetCompletedDownloadCount?.Invoke() ?? 0,
                iconStyle = telemetry.IconStyle,
                systemHealth = telemetry.SystemHealthScore,
                networkQuality = telemetry.NetworkQualityScore,
                isAcceptingDownloads = telemetry.IsAcceptingDownloads,
                recommendedPollInterval = telemetry.RecommendedPollIntervalMs,
                healthSummary = telemetry.HealthSummary
            };
        }

        private object HandleJob(string body, bool video)
        {
            if (!BrowserJob.TryParse(body, video, out var job))
                return new { status = "error", message = "Unsupported download URL" };
            if (Accept?.Invoke(job) != true)
                return new { status = "busy", message = "Download was not accepted" };
            return new { status = "ok", message = "Queued" };
        }

        private object HandleOpenApp()
        {
            OpenAppRequested?.Invoke(this, EventArgs.Empty);
            return new { status = "ok" };
        }

        private object HandleOpenHistory()
        {
            OpenHistoryRequested?.Invoke(this, EventArgs.Empty);
            return new { status = "ok" };
        }

        private object HandleStatus()
        {
            var telemetry = AIBridgeOrchestrator.Instance.GetTelemetryForExtension();

            return new
            {
                status = "ok",
                running = true,
                activeDownloads = GetActiveDownloadCount?.Invoke() ?? 0,
                completedDownloads = GetCompletedDownloadCount?.Invoke() ?? 0,
                systemHealth = telemetry.SystemHealthScore,
                networkQuality = telemetry.NetworkQualityScore,
                speedBytesPerSec = telemetry.SpeedBytesPerSec,
                healthSummary = telemetry.HealthSummary,
                isAcceptingDownloads = telemetry.IsAcceptingDownloads
            };
        }

        /// <summary>
        /// Full AI telemetry endpoint for the extension to make smart decisions.
        /// </summary>
        private static object HandleTelemetry()
        {
            var telemetry = AIBridgeOrchestrator.Instance.GetTelemetryForExtension();
            return new
            {
                status = "ok",
                telemetry
            };
        }

        private static object HandleIconStyle()
        {
            return new
            {
                status = "ok",
                iconStyle = SettingsService.CurrentSettings.AppIcon.ToString().ToLowerInvariant()
            };
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _cts?.Cancel();
            _cts?.Dispose();

            try { _listener?.Stop(); } catch { }
            try { _listener?.Close(); } catch { }
        }
    }
}
