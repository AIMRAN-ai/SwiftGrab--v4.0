using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SwiftGrab.Models.StreamCapture;

namespace SwiftGrab.Services.StreamCapture;

/// <summary>
/// Chrome Native Messaging Host.
///
/// Chrome Native Messaging protocol uses stdin/stdout with a 4-byte little-endian
/// length prefix before each JSON message. This host reads messages from the
/// browser extension, dispatches them to SwiftGrab's download pipeline, and
/// writes responses back.
///
/// Registration:
///   HKCU\Software\Google\Chrome\NativeMessagingHosts\com.swiftgrab.streamsniff
///   → points to NativeHostManifest.json which points to this executable.
///
/// Usage:
///   In App.xaml.cs startup, instantiate and run:
///   var nativeHost = services.GetRequiredService<NativeMessagingHost>();
///   _ = nativeHost.RunAsync(); // background task
/// </summary>
public sealed class NativeMessagingHost : IAsyncDisposable
{
    private readonly IStreamCaptureService _captureService;
    private readonly ILogger<NativeMessagingHost> _logger;
    private readonly CancellationTokenSource _cts = new();

    // Chrome protocol: 4-byte little-endian uint32 length prefix
    private const int LengthPrefixBytes = 4;
    private const int MaxMessageBytes   = 1024 * 1024; // 1 MB — Chrome's hard limit

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy        = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition      = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    public NativeMessagingHost(
        IStreamCaptureService captureService,
        ILogger<NativeMessagingHost> logger)
    {
        _captureService = captureService;
        _logger         = logger;
    }

    /// <summary>
    /// Main loop — reads messages from stdin until the browser disconnects.
    /// Should be started as a background task during app startup.
    /// </summary>
    public async Task RunAsync()
    {
        _logger.LogInformation("SwiftGrab Native Messaging Host started");

        // Switch stdin/stdout to binary mode (critical on Windows)
        var stdin  = new BinaryReader(Console.OpenStandardInput(),  Encoding.UTF8);
        var stdout = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8);

        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var message = await ReadMessageAsync(stdin);
                if (message is null) break; // browser disconnected

                var response = await ProcessMessageAsync(message);
                if (response is not null)
                {
                    await WriteMessageAsync(stdout, response);
                }
            }
        }
        catch (EndOfStreamException)
        {
            _logger.LogInformation("Browser disconnected");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Native host error");
        }
    }

    // ── Read ──────────────────────────────────────────────────────────────────

    private static async Task<NativeMessage?> ReadMessageAsync(BinaryReader reader)
    {
        try
        {
            // Read 4-byte length prefix
            var lengthBytes = reader.ReadBytes(LengthPrefixBytes);
            if (lengthBytes.Length < LengthPrefixBytes) return null;

            var length = BitConverter.ToUInt32(lengthBytes, 0);
            if (length == 0 || length > MaxMessageBytes)
                throw new InvalidDataException($"Invalid message length: {length}");

            var jsonBytes = reader.ReadBytes((int)length);
            if (jsonBytes.Length < length) return null;

            return JsonSerializer.Deserialize<NativeMessage>(jsonBytes, JsonOptions);
        }
        catch (IOException)
        {
            // Stream closed or disconnected
            return null;
        }
    }

    // ── Write ─────────────────────────────────────────────────────────────────

    private static async Task WriteMessageAsync(BinaryWriter writer, object response)
    {
        var json   = JsonSerializer.SerializeToUtf8Bytes(response, JsonOptions);
        var prefix = BitConverter.GetBytes((uint)json.Length);
        writer.Write(prefix);
        writer.Write(json);
        writer.Flush();
    }

    // ── Dispatch ──────────────────────────────────────────────────────────────

    private async Task<object?> ProcessMessageAsync(NativeMessage msg)
    {
        _logger.LogDebug("Received message type: {Type}", msg.Type);

        return msg.Type switch
        {
            "STREAM_CAPTURE" => await HandleStreamCaptureAsync(msg),
            "PING"           => new { type = "PONG", version = "1.0" },
            _                => new { type = "ERROR", error = $"Unknown message type: {msg.Type}" },
        };
    }

    private async Task<object> HandleStreamCaptureAsync(NativeMessage msg)
    {
        if (msg.Payload is null)
            return new { type = "ERROR", error = "Missing payload" };

        try
        {
            var payload = msg.Payload?.Deserialize<StreamCapturePayload>(JsonOptions);
            if (payload is null)
                return new { type = "ERROR", error = "Invalid payload" };

            var downloadId = await _captureService.EnqueueStreamDownloadAsync(payload);

            return new
            {
                type       = "ACK",
                downloadId,
                title      = payload.Title,
                segmentCount = payload.Segments?.Count ?? 0,
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to enqueue stream download");
            return new { type = "ERROR", error = ex.Message };
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}

// ─── Message Models ───────────────────────────────────────────────────────────

public sealed record NativeMessage(
    [property: JsonPropertyName("type")]    string Type,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("payload")] JsonElement? Payload
);
