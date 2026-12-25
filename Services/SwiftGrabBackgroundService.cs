using Microsoft.Extensions.Logging;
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
    /// Background service that runs the HTTP bridge listener for browser extension communication.
    /// This service runs independently, allowing downloads to be captured even when the main app UI is closed.
    /// When a download is requested and the main app isn't visible, it launches or activates the app.
    /// </summary>
    public sealed class SwiftGrabBackgroundService : IDisposable
    {
        private const int Port = 19615;
        private const string ListenPrefix = "http://127.0.0.1:19615/";

        private readonly ILogger<SwiftGrabBackgroundService>? _logger;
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

        // Delegates to get download counts from the app (set when app is running)
        public static Func<int>? GetActiveDownloadCount { get; set; }
        public static Func<int>? GetCompletedDownloadCount { get; set; }

        // Events for when the main app needs to handle requests
        public static event EventHandler<BrowserDownloadRequest>? DownloadRequested;
        public static event EventHandler<BrowserDownloadRequest>? VideoDownloadRequested;
        public static event EventHandler? OpenAppRequested;

        public SwiftGrabBackgroundService(ILogger<SwiftGrabBackgroundService>? logger = null)
        {
            _logger = logger;
        }

        /// <summary>
        /// Starts the background service.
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

                _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
                _logger?.LogInformation("SwiftGrab Background Service started on {Prefix}", ListenPrefix);
            }
            catch (HttpListenerException ex)
            {
                _logger?.LogError(ex, "Failed to start HTTP listener on port {Port}", Port);
                _listener?.Close();
                _listener = null;
            }
        }

        /// <summary>
        /// Stops the background service.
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
            _logger?.LogInformation("SwiftGrab Background Service stopped");
        }

        private async Task ListenLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && _listener?.IsListening == true)
            {
                try
                {
                    var context = await _listener.GetContextAsync().ConfigureAwait(false);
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
                    _logger?.LogError(ex, "Error accepting HTTP request");
                }
            }
        }

        private async Task HandleRequestAsync(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;

            // CORS headers
            response.AddHeader("Access-Control-Allow-Origin", "*");
            response.AddHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
            response.AddHeader("Access-Control-Allow-Headers", "Content-Type");
            response.ContentType = "application/json; charset=utf-8";

            try
            {
                if (request.HttpMethod == "OPTIONS")
                {
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }

                string path = request.Url?.AbsolutePath?.TrimEnd('/') ?? "";
                string body = "";

                if (request.HasEntityBody)
                {
                    using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
                    body = await reader.ReadToEndAsync();
                }

                object result = path switch
                {
                    "/api/ping" => HandlePing(),
                    "/api/download" => HandleDownload(body),
                    "/api/video" => HandleVideo(body),
                    "/api/open" or "/api/openApp" => HandleOpenApp(),
                    "/api/history" or "/api/openHistory" => HandleOpenHistory(),
                    "/api/status" => HandleStatus(),
                    "/api/recentDownloads" or "/api/getRecentDownloads" => HandleRecentDownloads(),
                    _ => new { status = "error", message = "Unknown endpoint" }
                };

                var json = JsonSerializer.Serialize(result, JsonOptions);
                var bytes = Encoding.UTF8.GetBytes(json);

                response.StatusCode = 200;
                response.ContentLength64 = bytes.Length;
                await response.OutputStream.WriteAsync(bytes);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error handling HTTP request");
                try
                {
                    var errorJson = JsonSerializer.Serialize(new { status = "error", message = ex.Message }, JsonOptions);
                    var errorBytes = Encoding.UTF8.GetBytes(errorJson);
                    response.StatusCode = 500;
                    response.ContentLength64 = errorBytes.Length;
                    await response.OutputStream.WriteAsync(errorBytes);
                }
                catch { }
            }
            finally
            {
                try { response.Close(); } catch { }
            }
        }

        private static object HandlePing()
        {
            return new
            {
                status = "ok",
                app = "SwiftGrab",
                version = "2.0",
                activeDownloads = GetActiveDownloadCount?.Invoke() ?? 0,
                completedDownloads = GetCompletedDownloadCount?.Invoke() ?? 0
            };
        }

        private object HandleDownload(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return new { status = "error", message = "Empty request body" };

            var downloadRequest = JsonSerializer.Deserialize<BrowserDownloadRequest>(body, JsonOptions);
            if (downloadRequest is null || string.IsNullOrWhiteSpace(downloadRequest.Url))
                return new { status = "error", message = "Invalid download request" };

            // Ensure the main app is running to handle the download
            EnsureMainAppRunning();

            // Raise event for the main app to handle
            DownloadRequested?.Invoke(this, downloadRequest);

            _logger?.LogInformation("Download request received: {Url}", downloadRequest.Url);
            return new { status = "ok", message = "Download queued" };
        }

        private object HandleVideo(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return new { status = "error", message = "Empty request body" };

            var videoRequest = JsonSerializer.Deserialize<BrowserDownloadRequest>(body, JsonOptions);
            if (videoRequest is null)
                return new { status = "error", message = "Invalid video request" };

            EnsureMainAppRunning();
            VideoDownloadRequested?.Invoke(this, videoRequest);

            _logger?.LogInformation("Video download request received: {Url}", videoRequest.Url);
            return new { status = "ok", message = "Video download queued" };
        }

        private object HandleOpenApp()
        {
            EnsureMainAppRunning();
            OpenAppRequested?.Invoke(this, EventArgs.Empty);
            return new { status = "ok" };
        }

        private object HandleOpenHistory()
        {
            EnsureMainAppRunning();
            OpenAppRequested?.Invoke(this, EventArgs.Empty);
            return new { status = "ok" };
        }

        private static object HandleStatus()
        {
            return new
            {
                status = "ok",
                running = true,
                activeDownloads = GetActiveDownloadCount?.Invoke() ?? 0,
                completedDownloads = GetCompletedDownloadCount?.Invoke() ?? 0
            };
        }

        private static object HandleRecentDownloads()
        {
            try
            {
                var history = DownloadHistoryService.Instance.Load().ToList();
                var recent = new System.Collections.Generic.List<object>();

                int count = 0;
                for (int i = history.Count - 1; i >= 0 && count < 5; i--, count++)
                {
                    var item = history[i];
                    recent.Add(new
                    {
                        fileName = item.Title,
                        size = item.BytesDownloaded,
                        progress = item.BytesDownloaded > 0 ? 100 : 0,
                        status = item.Status
                    });
                }

                return new { status = "ok", downloads = recent };
            }
            catch
            {
                return new { status = "ok", downloads = Array.Empty<object>() };
            }
        }

        /// <summary>
        /// Ensures the main SwiftGrab application is running.
        /// If not, launches it.
        /// </summary>
        private void EnsureMainAppRunning()
        {
            try
            {
                // Check if SwiftGrab process is already running
                var currentProcessName = Process.GetCurrentProcess().ProcessName;
                var swiftGrabProcesses = Process.GetProcessesByName(currentProcessName);

                // If only this background service is running (count = 1), launch the main app
                if (swiftGrabProcesses.Length <= 1)
                {
                    var exePath = Process.GetCurrentProcess().MainModule?.FileName;
                    if (!string.IsNullOrEmpty(exePath))
                    {
                        _logger?.LogInformation("Launching main SwiftGrab app...");
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = exePath,
                            UseShellExecute = true
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Failed to launch main app");
            }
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
