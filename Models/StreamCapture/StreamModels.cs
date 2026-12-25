using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SwiftGrab.Models.StreamCapture;

// ─── Incoming from Browser Extension ─────────────────────────────────────────

/// <summary>
/// Full stream capture payload sent by the browser extension.
/// Maps 1:1 to the JS buildPayload() output in background.js.
/// </summary>
public sealed record StreamCapturePayload
{
    [JsonPropertyName("streamType")]
    public string StreamType { get; init; } = string.Empty;   // "HLS" | "DASH"

    [JsonPropertyName("manifestUrl")]
    public string ManifestUrl { get; init; } = string.Empty;

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("duration")]
    public double? Duration { get; init; }   // seconds, null for live

    [JsonPropertyName("isLive")]
    public bool IsLive { get; init; }

    [JsonPropertyName("selectedVariant")]
    public int SelectedVariant { get; init; }

    [JsonPropertyName("variants")]
    public List<StreamVariant> Variants { get; init; } = new();

    [JsonPropertyName("segments")]
    public List<StreamSegment> Segments { get; init; } = new();

    [JsonPropertyName("audioTracks")]
    public List<AudioTrack>? AudioTracks { get; init; }

    [JsonPropertyName("headers")]
    public Dictionary<string, string> Headers { get; init; } = new();

    [JsonPropertyName("outputFormat")]
    public string OutputFormat { get; init; } = "mp4";       // mp4 | mkv | ts

    [JsonPropertyName("sourceTabUrl")]
    public string? SourceTabUrl { get; init; }

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; init; }

    [JsonPropertyName("contentProtection")]
    public ContentProtectionInfo? ContentProtection { get; init; }
}

public sealed record StreamVariant
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("bandwidth")]
    public int Bandwidth { get; init; }

    [JsonPropertyName("resolution")]
    public string? Resolution { get; init; }    // "1920x1080"

    [JsonPropertyName("frameRate")]
    public string? FrameRate { get; init; }

    [JsonPropertyName("codecs")]
    public string? Codecs { get; init; }

    [JsonPropertyName("label")]
    public string? Label { get; init; }

    [JsonPropertyName("uri")]
    public string? Uri { get; init; }   // HLS variant playlist URL (resolved at download time)
}

public sealed record StreamSegment
{
    [JsonPropertyName("index")]
    public int Index { get; init; }

    [JsonPropertyName("uri")]
    public string Uri { get; init; } = string.Empty;

    [JsonPropertyName("duration")]
    public double Duration { get; init; }   // seconds

    [JsonPropertyName("isInit")]
    public bool IsInit { get; init; }       // initialization segment (DASH)

    [JsonPropertyName("key")]
    public EncryptionKey? Key { get; init; }

    [JsonPropertyName("byteRange")]
    public ByteRange? ByteRange { get; init; }
}

public sealed record EncryptionKey
{
    [JsonPropertyName("method")]
    public string Method { get; init; } = string.Empty;   // NONE | AES-128 | SAMPLE-AES

    [JsonPropertyName("uri")]
    public string? Uri { get; init; }

    [JsonPropertyName("iv")]
    public string? Iv { get; init; }     // hex string
}

public sealed record ByteRange(
    [property: JsonPropertyName("length")] int Length,
    [property: JsonPropertyName("offset")] int? Offset
);

public sealed record AudioTrack
{
    [JsonPropertyName("lang")]
    public string Lang { get; init; } = "und";

    [JsonPropertyName("label")]
    public string? Label { get; init; }

    [JsonPropertyName("mimeType")]
    public string? MimeType { get; init; }
}

public sealed record ContentProtectionInfo
{
    [JsonPropertyName("system")]
    public string System { get; init; } = string.Empty;   // "Widevine" | "PlayReady"

    [JsonPropertyName("protected")]
    public bool Protected { get; init; }
}

// ─── Internal SwiftGrab Download Item ────────────────────────────────────────

/// <summary>
/// Translated from StreamCapturePayload into SwiftGrab's internal download model.
/// Extends the existing VideoDownloadItem for compatibility with DownloadCoordinator.
/// </summary>
public sealed class StreamDownloadItem
{
    public Guid   Id             { get; } = Guid.NewGuid();
    public string Title          { get; set; } = string.Empty;
    public string ManifestUrl    { get; set; } = string.Empty;
    public StreamType Type       { get; set; }
    public double? TotalDuration { get; set; }
    public bool   IsLive         { get; set; }
    public string OutputFormat   { get; set; } = "mp4";
    public string OutputPath     { get; set; } = string.Empty;

    /// <summary>All resolved segment URLs in download order.</summary>
    public List<StreamSegment> Segments { get; set; } = new();

    /// <summary>Selected quality variant (from user choice in popup).</summary>
    public StreamVariant? SelectedVariant { get; set; }

    /// <summary>Headers to replay with every segment request (cookies, auth).</summary>
    public Dictionary<string, string> ReplayHeaders { get; set; } = new();

    /// <summary>Separate audio track to merge (DASH streams often split A/V).</summary>
    public List<StreamSegment>? AudioSegments { get; set; }

    // Progress tracking
    public int SegmentsTotal     { get; set; }
    public int SegmentsCompleted { get; set; }
    public long BytesDownloaded  { get; set; }
    public DownloadState State   { get; set; } = DownloadState.Queued;
    public DateTime CreatedAt    { get; set; } = DateTime.UtcNow;
    public string? ErrorMessage  { get; set; }

    public double ProgressPercent =>
        SegmentsTotal > 0 ? (double)SegmentsCompleted / SegmentsTotal * 100 : 0;
}

public enum StreamType { HLS, DASH }

public enum DownloadState
{
    Queued,
    Resolving,   // fetching variant playlist (HLS master → media)
    Downloading,
    Merging,
    Completed,
    Failed,
    Cancelled,
}
