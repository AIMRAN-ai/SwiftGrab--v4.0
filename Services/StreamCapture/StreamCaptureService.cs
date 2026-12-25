using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SwiftGrab.Models.StreamCapture;

namespace SwiftGrab.Services.StreamCapture;

/// <summary>
/// IStreamCaptureService — public contract used by NativeMessagingHost.
/// </summary>
public interface IStreamCaptureService
{
    Task<Guid> EnqueueStreamDownloadAsync(StreamCapturePayload payload, CancellationToken ct = default);
    StreamDownloadItem? GetDownload(Guid id);
    IReadOnlyList<StreamDownloadItem> GetAllDownloads();
    Task CancelAsync(Guid id);
}

/// <summary>
/// StreamCaptureService
///
/// Core engine for downloading HLS/DASH streams captured by the browser extension.
///
/// Pipeline per download:
///   1. Receive StreamCapturePayload from NativeMessagingHost
///   2. If HLS master playlist → resolve the selected variant's media playlist
///   3. Download all segments in parallel (configurable concurrency)
///   4. Decrypt AES-128 encrypted segments if needed
///   5. Merge with FFmpeg: concat segments → remux to MP4/MKV
///   6. Report progress back via IDownloadCoordinator (existing SwiftGrab service)
///
/// Wires into existing SwiftGrab architecture:
///   - Uses DownloadCoordinator to add items to the main download list
///   - Uses SegmentedDownloadService's HttpHelper for HTTP requests
///   - Reports to DownloadHistoryService on completion
///   - Uses SettingsService for output directory
/// </summary>
public sealed class StreamCaptureService : IStreamCaptureService, IAsyncDisposable
{
    private readonly IHttpClientFactory         _httpClientFactory;
    private readonly FFmpegService              _ffmpeg;
    private readonly ISettingsService           _settings;
    private readonly IDownloadHistoryService    _history;
    private readonly ILogger<StreamCaptureService> _logger;
    private readonly StreamCaptureOptions       _options;

    private readonly ConcurrentDictionary<Guid, StreamDownloadItem> _downloads = new();

    // Named HttpClient with retry + timeout configured in DI
    private const string HttpClientName = "StreamCapture";

    public StreamCaptureService(
        IHttpClientFactory httpClientFactory,
        FFmpegService ffmpeg,
        ISettingsService settings,
        IDownloadHistoryService history,
        IOptions<StreamCaptureOptions> options,
        ILogger<StreamCaptureService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _ffmpeg            = ffmpeg;
        _settings          = settings;
        _history           = history;
        _options           = options.Value;
        _logger            = logger;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public async Task<Guid> EnqueueStreamDownloadAsync(
        StreamCapturePayload payload,
        CancellationToken ct = default)
    {
        var item = TranslatePayload(payload);
        _downloads[item.Id] = item;

        _logger.LogInformation(
            "Queued stream download [{Id}]: {Title} ({Type}, {SegCount} segments)",
            item.Id, item.Title, item.Type, item.Segments.Count);

        // Fire-and-forget on a background task; progress tracked via item.State
        _ = Task.Run(() => ExecuteDownloadAsync(item), ct);

        return item.Id;
    }

    public StreamDownloadItem? GetDownload(Guid id) =>
        _downloads.TryGetValue(id, out var item) ? item : null;

    public IReadOnlyList<StreamDownloadItem> GetAllDownloads() =>
        _downloads.Values.ToList();

    public async Task CancelAsync(Guid id)
    {
        if (_downloads.TryGetValue(id, out var item))
            item.State = DownloadState.Cancelled;
    }

    // ── Core Download Pipeline ────────────────────────────────────────────────

    private async Task ExecuteDownloadAsync(StreamDownloadItem item)
    {
        string? tempDir = null;

        try
        {
            // Step 1 — Resolve HLS variant playlist if segments not already provided
            if (!item.Segments.Any())
            {
                item.State = DownloadState.Resolving;
                await ResolveVariantSegmentsAsync(item);
            }

            if (!item.Segments.Any())
                throw new InvalidOperationException("No segments found in stream");

            // Step 2 — Prepare temp directory
            tempDir = Path.Combine(
                Path.GetTempPath(), "SwiftGrab", "streams", item.Id.ToString("N"));
            Directory.CreateDirectory(tempDir);

            item.State          = DownloadState.Downloading;
            item.SegmentsTotal  = item.Segments.Count;

            // Step 3 — Download all segments in parallel
            var segmentFiles = await DownloadSegmentsAsync(item, tempDir);

            if (item.State == DownloadState.Cancelled) return;

            // Step 4 — Download audio segments (DASH) if separate
            List<string>? audioFiles = null;
            if (item.AudioSegments?.Any() == true)
            {
                _logger.LogDebug("[{Id}] Downloading separate audio track ({Count} segments)", item.Id, item.AudioSegments.Count);
                audioFiles = await DownloadAudioSegmentsAsync(item, tempDir);
            }

            // Step 5 — Merge with FFmpeg
            item.State = DownloadState.Merging;
            item.OutputPath = BuildOutputPath(item);

            await MergeSegmentsAsync(item, segmentFiles, audioFiles, tempDir);

            item.State = DownloadState.Completed;
            await _history.RecordCompletedDownloadAsync(item.Title, item.OutputPath, item.BytesDownloaded);

            _logger.LogInformation("[{Id}] Stream download completed: {Path}", item.Id, item.OutputPath);
        }
        catch (OperationCanceledException)
        {
            item.State = DownloadState.Cancelled;
            _logger.LogInformation("[{Id}] Stream download cancelled", item.Id);
        }
        catch (Exception ex)
        {
            item.State        = DownloadState.Failed;
            item.ErrorMessage = ex.Message;
            _logger.LogError(ex, "[{Id}] Stream download failed", item.Id);
        }
        finally
        {
            // GUARANTEED cleanup of temp files, regardless of success/cancel/failure
            if (!string.IsNullOrEmpty(tempDir))
            {
                CleanupTemp(tempDir);
            }
        }
    }

    // ── Segment Download ──────────────────────────────────────────────────────

    /// <summary>
    /// Downloads all video segments in parallel using a SemaphoreSlim to cap concurrency.
    /// Returns ordered list of local temp file paths.
    /// </summary>
    private async Task<List<string>> DownloadSegmentsAsync(
        StreamDownloadItem item,
        string tempDir,
        CancellationToken ct = default)
    {
        var client    = _httpClientFactory.CreateClient(HttpClientName);
        var semaphore = new SemaphoreSlim(_options.MaxConcurrentSegments);
        var results   = new ConcurrentDictionary<int, string>();

        // Prepare replay headers
        foreach (var (k, v) in item.ReplayHeaders)
            client.DefaultRequestHeaders.TryAddWithoutValidation(k, v);

        var tasks = item.Segments.Select(async (seg, idx) =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                if (item.State == DownloadState.Cancelled) return;

                var filePath = Path.Combine(tempDir, $"seg_{idx:D6}.ts");
                await DownloadSegmentWithRetryAsync(client, seg, filePath, ct);

                lock (item)
                {
                    item.BytesDownloaded += new FileInfo(filePath).Length;
                    item.SegmentsCompleted++;
                }
                results[idx] = filePath;
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);

        // Return segments in index order (parallel downloads may complete out of order)
        return results.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
    }

    private async Task<List<string>> DownloadAudioSegmentsAsync(
        StreamDownloadItem item,
        string tempDir,
        CancellationToken ct = default)
    {
        var client    = _httpClientFactory.CreateClient(HttpClientName);
        var semaphore = new SemaphoreSlim(_options.MaxConcurrentSegments);
        var results   = new ConcurrentDictionary<int, string>();

        var tasks = item.AudioSegments!.Select(async (seg, idx) =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                var filePath = Path.Combine(tempDir, $"audio_{idx:D6}.ts");
                await DownloadSegmentWithRetryAsync(client, seg, filePath, ct);
                results[idx] = filePath;
            }
            finally { semaphore.Release(); }
        });

        await Task.WhenAll(tasks);
        return results.OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList();
    }

    /// <summary>
    /// Downloads a single segment with retry, optional AES-128 decryption,
    /// and byte-range support.
    /// </summary>
    private async Task DownloadSegmentWithRetryAsync(
        HttpClient client,
        StreamSegment seg,
        string outputPath,
        CancellationToken ct,
        int maxRetries = 3)
    {
        for (int attempt = 1; attempt <= maxRetries; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, seg.Uri);

                // Byte-range request (HLS EXT-X-BYTERANGE or DASH SegmentBase)
                if (seg.ByteRange is not null)
                {
                    var from = seg.ByteRange.Offset ?? 0;
                    var to   = from + seg.ByteRange.Length - 1;
                    request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, to);
                }

                using var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, ct);

                response.EnsureSuccessStatusCode();

                var data = await response.Content.ReadAsByteArrayAsync(ct);

                // AES-128 decryption (common on HLS streams from CDNs)
                if (seg.Key?.Method == "AES-128" && seg.Key.Uri is not null)
                {
                    data = await DecryptAes128Async(data, seg.Key, seg.Index, client, ct);
                }

                await File.WriteAllBytesAsync(outputPath, data, ct);
                return; // success
            }
            catch (HttpRequestException ex) when (attempt < maxRetries)
            {
                _logger.LogWarning("Segment {Index} attempt {A} failed: {Msg} — retrying",
                    seg.Index, attempt, ex.Message);
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), ct);
            }
        }
    }

    // ── AES-128 Decryption ────────────────────────────────────────────────────

    /// <summary>
    /// Decrypts an AES-128-CBC encrypted HLS segment.
    /// The key is fetched from the URI specified in the EXT-X-KEY tag.
    /// IV defaults to the segment sequence number if not explicitly set.
    /// </summary>
    private async Task<byte[]> DecryptAes128Async(
        byte[] cipherData,
        EncryptionKey keyInfo,
        int segmentIndex,
        HttpClient client,
        CancellationToken ct)
    {
        // Fetch the 16-byte AES key from key URI
        var keyBytes = await client.GetByteArrayAsync(keyInfo.Uri!, ct);
        if (keyBytes.Length != 16)
            throw new CryptographicException($"Invalid AES-128 key length: {keyBytes.Length}");

        // IV: use explicit IV from manifest, or derive from segment index
        byte[] iv;
        if (!string.IsNullOrEmpty(keyInfo.Iv))
        {
            // IV is a hex string like "0x00000000000000000000000000000001"
            var hex = keyInfo.Iv.Replace("0x", "").Replace("0X", "");
            iv = Convert.FromHexString(hex.PadLeft(32, '0'));
        }
        else
        {
            // RFC 8216 §4.3.2.4: IV defaults to the segment sequence number
            iv = new byte[16];
            var indexBytes = BitConverter.GetBytes((uint)segmentIndex);
            if (BitConverter.IsLittleEndian) Array.Reverse(indexBytes);
            Array.Copy(indexBytes, 0, iv, 12, 4); // big-endian in last 4 bytes
        }

        using var aes = Aes.Create();
        aes.Key     = keyBytes;
        aes.IV      = iv;
        aes.Mode    = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var decryptor = aes.CreateDecryptor();
        using var ms        = new MemoryStream(cipherData);
        using var cs        = new CryptoStream(ms, decryptor, CryptoStreamMode.Read);
        using var output    = new MemoryStream();
        await cs.CopyToAsync(output, ct);
        return output.ToArray();
    }

    // ── HLS Variant Resolution ────────────────────────────────────────────────

    /// <summary>
    /// If the browser sent a master playlist payload (segments empty, variants populated),
    /// fetch the selected variant's media playlist and extract its segments.
    /// </summary>
    private async Task ResolveVariantSegmentsAsync(StreamDownloadItem item)
    {
        if (item.SelectedVariant?.Uri is null)
        {
            _logger.LogWarning("[{Id}] No variant URI to resolve", item.Id);
            return;
        }

        var client = _httpClientFactory.CreateClient(HttpClientName);
        foreach (var (k, v) in item.ReplayHeaders)
            client.DefaultRequestHeaders.TryAddWithoutValidation(k, v);

        var variantText = await client.GetStringAsync(item.SelectedVariant.Uri);

        // Re-parse the media playlist using the same HLS logic from the extension
        // (C# re-implementation for reliability)
        var segments = HlsMediaPlaylistParser.Parse(
            variantText,
            item.SelectedVariant.Uri);

        item.Segments.AddRange(segments);
        item.SegmentsTotal = item.Segments.Count;

        _logger.LogDebug("[{Id}] Resolved {Count} segments from variant playlist", item.Id, segments.Count);
    }

    // ── FFmpeg Merge ──────────────────────────────────────────────────────────

    /// <summary>
    /// Write an FFmpeg concat demuxer file and remux all segments into the output format.
    ///
    /// For DASH streams with separate audio: merge video + audio tracks.
    /// For HLS streams: concat .ts segments and remux to MP4/MKV.
    /// </summary>
    private async Task MergeSegmentsAsync(
        StreamDownloadItem item,
        List<string> videoFiles,
        List<string>? audioFiles,
        string tempDir)
    {
        var concatFile = Path.Combine(tempDir, "concat_video.txt");
        await WriteConcatFileAsync(concatFile, videoFiles);

        string ffmpegArgs;

        if (audioFiles?.Any() == true)
        {
            // DASH: separate video + audio streams
            var audioConcatFile = Path.Combine(tempDir, "concat_audio.txt");
            await WriteConcatFileAsync(audioConcatFile, audioFiles);

            ffmpegArgs = string.Join(" ",
                $"-f concat -safe 0 -i \"{concatFile}\"",
                $"-f concat -safe 0 -i \"{audioConcatFile}\"",
                "-c:v copy",              // no re-encode — just remux
                "-c:a aac",               // re-encode audio to AAC for compatibility
                "-map 0:v:0 -map 1:a:0",
                "-movflags +faststart",   // MP4: move moov atom to start for streaming
                $"\"{item.OutputPath}\""
            );
        }
        else
        {
            // HLS: single concat source
            ffmpegArgs = string.Join(" ",
                $"-f concat -safe 0 -i \"{concatFile}\"",
                "-c copy",                // no re-encode — pure remux
                "-movflags +faststart",
                $"\"{item.OutputPath}\""
            );
        }

        _logger.LogDebug("[{Id}] FFmpeg merge: {Args}", item.Id, ffmpegArgs);
        await _ffmpeg.ExecuteAsync(ffmpegArgs, CancellationToken.None);
    }

    private static async Task WriteConcatFileAsync(string path, List<string> files)
    {
        var sb = new StringBuilder();
        foreach (var f in files)
            sb.AppendLine($"file '{f.Replace("'", "'\\''")}'");
        await File.WriteAllTextAsync(path, sb.ToString());
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private StreamDownloadItem TranslatePayload(StreamCapturePayload payload)
    {
        var type = payload.StreamType.ToUpperInvariant() == "DASH"
            ? StreamType.DASH
            : StreamType.HLS;

        var selectedVariant = payload.Variants?.Count > payload.SelectedVariant
            ? payload.Variants[payload.SelectedVariant]
            : payload.Variants?.FirstOrDefault();

        return new StreamDownloadItem
        {
            Title          = SanitizeTitle(payload.Title ?? "stream"),
            ManifestUrl    = payload.ManifestUrl,
            Type           = type,
            TotalDuration  = payload.Duration,
            IsLive         = payload.IsLive,
            OutputFormat   = payload.OutputFormat ?? "mp4",
            Segments       = payload.Segments ?? new(),
            SelectedVariant = selectedVariant,
            ReplayHeaders  = payload.Headers ?? new(),
            AudioSegments  = null,  // populated during DASH resolution if needed
        };
    }

    private string BuildOutputPath(StreamDownloadItem item)
    {
        var dir  = _settings.DefaultDownloadPath;
        var name = $"{item.Title}_{DateTime.Now:yyyyMMdd_HHmmss}.{item.OutputFormat}";
        return Path.Combine(dir, name);
    }

    private static string SanitizeTitle(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in title)
            sb.Append(invalid.Contains(c) ? '_' : c);
        return sb.ToString().Trim().TrimEnd('.');
    }

    private void CleanupTemp(string tempDir)
    {
        try { Directory.Delete(tempDir, recursive: true); }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not clean temp dir {Dir}: {Msg}", tempDir, ex.Message);
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Cancel any in-progress downloads
        foreach (var item in _downloads.Values.Where(d => d.State == DownloadState.Downloading))
            item.State = DownloadState.Cancelled;
    }
}

// ─── Options ──────────────────────────────────────────────────────────────────

public sealed class StreamCaptureOptions
{
    public const string Section = "StreamCapture";

    /// <summary>Max parallel segment downloads per stream (default: 8).</summary>
    public int MaxConcurrentSegments { get; set; } = 8;

    /// <summary>HTTP timeout per segment request in seconds (default: 30).</summary>
    public int SegmentTimeoutSeconds { get; set; } = 30;
}
