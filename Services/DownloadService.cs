using SwiftGrab.Models;
using SwiftGrab.Helpers;
using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftGrab.Services;

/// <summary>
/// Manages HTTP-based downloads with resumable/segmented support, retry logic, and streaming writes.
/// Optimized for concurrent downloads with minimal GC pressure via ArrayPool buffering.
/// </summary>
public class DownloadService
{
    private readonly HttpClient _httpClient = HttpHelper.SharedClient;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _downloadTokens = new();

    /// <summary>
    /// Buffer size for network reads and disk writes (256 KB for optimal throughput).
    /// </summary>
    private const int BufferSize = 256 * 1024;

    /// <summary>
    /// Event raised to report status changes for logging/UI.
    /// </summary>
    public event EventHandler<string>? StatusChanged;

    public async Task StartAsync(DownloadItem item, DownloadSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(settings);

        if (string.IsNullOrWhiteSpace(item.Url)) 
            throw new ArgumentException("Url is required", nameof(item));
        if (string.IsNullOrWhiteSpace(settings.SaveDirectory)) 
            throw new ArgumentException("SaveDirectory is required", nameof(settings));

        try
        {
            Directory.CreateDirectory(settings.SaveDirectory);
        }
        catch (Exception ex)
        {
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException("DownloadService: Failed to create download directory", ex);
            throw;
        }

        var cts = new CancellationTokenSource();
        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, cancellationToken);
        _downloadTokens[item.Id] = cts;
        item.Status = DownloadStatus.Downloading;

        var maxRetries = SettingsService.CurrentSettings.RetryAttempts;
        var retryDelay = SettingsService.CurrentSettings.RetryDelaySeconds;

        try
        {
            await RetryPolicy.ExecuteAsync(
                async ct => await DownloadCoreAsync(item, settings, ct).ConfigureAwait(false),
                maxRetries: maxRetries,
                baseDelaySeconds: retryDelay,
                cancellationToken: linkedCts.Token,
                onRetry: (ex, attempt, delay) =>
                {
                    item.StatusDetail = $"Retry {attempt}/{maxRetries} in {delay.TotalSeconds:F0}s — {ex.Message}";
                    StatusChanged?.Invoke(this, $"{item.FileName}: Retry {attempt}/{maxRetries} after {ex.Message}");
                }).ConfigureAwait(false);

            item.Status = DownloadStatus.Completed;
            item.StatusDetail = "Download complete";
        }
        catch (OperationCanceledException)
        {
            // Distinguish between internal pause (cts) and external cancel (cancellationToken)
            item.Status = cancellationToken.IsCancellationRequested
                ? DownloadStatus.Canceled
                : DownloadStatus.Paused;
        }
        catch (HttpRequestException ex)
        {
            item.Status = DownloadStatus.Failed;
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException($"DownloadService: HTTP error downloading {item.FileName}", ex);
            throw;
        }
        catch (IOException ex)
        {
            item.Status = DownloadStatus.Failed;
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException($"DownloadService: I/O error downloading {item.FileName}", ex);
            throw;
        }
        catch (Exception ex)
        {
            item.Status = DownloadStatus.Failed;
            (App.Services.GetService(typeof(AppDiagnostics)) as AppDiagnostics)?.ReportException($"DownloadService: Unexpected error downloading {item.FileName}", ex);
            throw;
        }
        finally
        {
            // Remove from dictionary first to prevent Cancel() racing with Dispose().
            // Dispose linked CTS before its source to avoid accessing a disposed token.
            _downloadTokens.TryRemove(item.Id, out _);
            linkedCts.Dispose();
            cts.Dispose();
        }
    }

    private async Task DownloadCoreAsync(DownloadItem item, DownloadSettings settings, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, item.Url);
        if (item.DownloadedBytes > 0)
        {
            request.Headers.Range = new RangeHeaderValue(item.DownloadedBytes, null);
        }

        // Apply connection timeout from settings
        var timeoutSeconds = SettingsService.CurrentSettings.ConnectionTimeout;
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        using var linkedTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linkedTimeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        item.TotalBytes = item.DownloadedBytes + (response.Content.Headers.ContentLength ?? 0);
        var filePath = Path.Combine(settings.SaveDirectory, item.FileName);
        await using var stream = await response.Content.ReadAsStreamAsync(linkedTimeout.Token).ConfigureAwait(false);

        // FIXED: Use OpenOrCreate + Seek for resume instead of Append.
        // FileMode.Append prevents seeking, which means if a server returns overlapping
        // data on resume, we'd get a corrupted file. OpenOrCreate + Seek is correct.
        var mode = (item.DownloadedBytes > 0 && !item.OverwriteExisting)
            ? FileMode.OpenOrCreate
            : FileMode.Create;

        await using var fileStream = new FileStream(filePath, mode, FileAccess.Write, FileShare.None,
            bufferSize: BufferSize, useAsync: true);

        if (item.DownloadedBytes > 0 && !item.OverwriteExisting)
        {
            fileStream.Seek(item.DownloadedBytes, SeekOrigin.Begin);
        }

        // FIXED: Use ArrayPool to avoid allocating a new byte[] on every call.
        // Under concurrent downloads this eliminates significant GC Gen2 pressure.
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                item.DownloadedBytes += read;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Cancel(string id)
    {
        ArgumentNullException.ThrowIfNull(id);

        if (_downloadTokens.TryGetValue(id, out var cts))
        {
            cts.Cancel();
        }
    }
}
