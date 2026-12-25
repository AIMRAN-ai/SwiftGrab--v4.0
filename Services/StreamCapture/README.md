# StreamCapture Module - README

## Overview

The **StreamCapture Module** enables SwiftGrab to capture, download, and merge HLS/DASH streams directly from web browsers using a Chrome browser extension. This module implements a complete end-to-end pipeline for professional-grade stream downloading with advanced features like parallel segment downloads, AES-128 decryption, and FFmpeg remuxing.

## Features

### Core Capabilities
- ✅ **HLS Stream Support**
  - Master playlist resolution
  - Variant selection (quality chooser)
  - Segment duration and sequence tracking
  - Byte-range requests

- ✅ **DASH Stream Support**
  - Audio/video track separation
  - Separate audio track merging
  - SegmentBase byte-range support
  - Adaptation set selection

- ✅ **Encryption & Security**
  - AES-128-CBC decryption
  - Key fetching from EXT-X-KEY URIs
  - IV derivation (explicit or sequence-based)
  - Request header replay (cookies, auth)

- ✅ **Download Optimization**
  - Parallel segment downloads (configurable concurrency)
  - Automatic retry with exponential backoff
  - HTTP circuit-breaker and timeout handling
  - Progress tracking per-segment

- ✅ **Output Processing**
  - FFmpeg remuxing (no re-encode for speed)
  - Multiple format support (MP4, MKV, TS)
  - Fast moov atom positioning for streaming
  - Optional frame rate and codec preservation

- ✅ **Management & Monitoring**
  - Live download status in UI
  - Cancel in-flight downloads
  - History integration
  - Comprehensive structured logging

## Architecture

```
Browser Extension (HLS/DASH Interception)
				↓
Chrome Native Messaging (stdin/stdout IPC)
				↓
NativeMessagingHost (Receives StreamCapturePayload)
				↓
StreamCaptureService (Orchestrates Pipeline)
	├─ ResolveVariantSegmentsAsync (HLS Parser)
	├─ DownloadSegmentsAsync (Parallel Download)
	├─ DecryptAes128Async (Decryption)
	└─ MergeSegmentsAsync (FFmpeg)
				↓
InnovationsDialog (UI: Monitor & Manage)
```

## File Structure

```
Services/StreamCapture/
├── StreamCaptureService.cs          Core download pipeline engine
├── HlsMediaPlaylistParser.cs        HLS M3U8 parser
├── NativeMessagingHost.cs           Browser IPC bridge
└── ServiceCollectionExtensions.cs   DI registration

Models/StreamCapture/
└── StreamModels.cs                  Data contracts

Views/
├── InnovationsDialog.xaml           UI showcase & management
└── InnovationsDialog.xaml.cs        Dialog code-behind
```

## Quick Start

### 1. Initialize in App.xaml.cs
```csharp
using SwiftGrab.Services.StreamCapture;

public partial class App : Application
{
	public IServiceProvider ServiceProvider { get; private set; }

	protected override void OnStartup(StartupEventArgs e)
	{
		var services = new ServiceCollection();
		services.AddStreamCapture(configuration.GetSection("StreamCapture"));
		ServiceProvider = services.BuildServiceProvider();

		var nativeHost = ServiceProvider.GetRequiredService<NativeMessagingHost>();
		_ = nativeHost.RunAsync();  // Start background messaging host

		new MainWindow().Show();
	}
}
```

### 2. Configure appsettings.json
```json
{
  "StreamCapture": {
	"MaxConcurrentSegments": 8,
	"SegmentTimeoutSeconds": 30
  }
}
```

### 3. Register Browser Extension
```powershell
# Windows Registry
$path = "HKCU:\Software\Google\Chrome\NativeMessagingHosts\com.swiftgrab.downloader"
New-Item $path -Force | Out-Null
New-ItemProperty $path -Name "(Default)" -Value "C:\path\to\NativeHostManifest.json" -Force | Out-Null
```

### 4. Access UI
- Click **Innovations** button in main toolbar
- View active downloads with progress
- Cancel operations as needed

## API Reference

### IStreamCaptureService
```csharp
public interface IStreamCaptureService
{
	// Enqueue a stream capture from browser
	Task<Guid> EnqueueStreamDownloadAsync(
		StreamCapturePayload payload,
		CancellationToken ct = default);

	// Get download by ID
	StreamDownloadItem? GetDownload(Guid id);

	// Get all active downloads
	IReadOnlyList<StreamDownloadItem> GetAllDownloads();

	// Cancel a download
	Task CancelAsync(Guid id);
}
```

### StreamCapturePayload (from Browser)
```csharp
public sealed record StreamCapturePayload
{
	public string StreamType { get; init; }        // "HLS" | "DASH"
	public string ManifestUrl { get; init; }      // Master/variant/init segment URL
	public string? Title { get; init; }            // Stream title
	public double? Duration { get; init; }         // seconds (null for live)
	public bool IsLive { get; init; }              // Live stream flag
	public int SelectedVariant { get; init; }      // Quality index
	public List<StreamVariant> Variants { get; }   // Quality options
	public List<StreamSegment> Segments { get; }   // Pre-parsed segments (if available)
	public List<AudioTrack>? AudioTracks { get; }  // DASH audio tracks
	public Dictionary<string, string> Headers { get; }  // Cookies, auth
	public string OutputFormat { get; init; }      // "mp4" | "mkv" | "ts"
	public ContentProtectionInfo? ContentProtection { get; init; }  // DRM info
}
```

### StreamDownloadItem (Internal State)
```csharp
public sealed class StreamDownloadItem
{
	public Guid Id { get; }
	public string Title { get; set; }
	public StreamType Type { get; set; }           // HLS or DASH
	public DownloadState State { get; set; }       // Queued → Downloading → Merging → Completed
	public int SegmentsTotal { get; set; }
	public int SegmentsCompleted { get; set; }
	public long BytesDownloaded { get; set; }
	public double ProgressPercent { get; }         // 0.0 to 100.0
	public string? ErrorMessage { get; set; }
	// ... (full model in StreamModels.cs)
}
```

## Configuration

### StreamCaptureOptions
```csharp
public sealed class StreamCaptureOptions
{
	public int MaxConcurrentSegments { get; set; } = 8;      // Parallel downloads
	public int SegmentTimeoutSeconds { get; set; } = 30;     // Per-segment timeout
}
```

### Logging
Configure in appsettings.json:
```json
{
  "Logging": {
	"LogLevel": {
	  "SwiftGrab.Services.StreamCapture": "Debug"  // or "Information"
	}
  }
}
```

## Examples

### Download HLS Stream
```csharp
var payload = new StreamCapturePayload
{
	StreamType = "HLS",
	ManifestUrl = "https://example.com/master.m3u8",
	Title = "My Stream",
	OutputFormat = "mp4",
	Headers = new() { { "Cookie", "session=abc123" } }
};

var downloadId = await streamCaptureService.EnqueueStreamDownloadAsync(payload);
var item = streamCaptureService.GetDownload(downloadId);
Console.WriteLine($"Progress: {item.ProgressPercent}%");
```

### Cancel Download
```csharp
await streamCaptureService.CancelAsync(downloadId);
```

### Monitor Downloads
```csharp
var allDownloads = streamCaptureService.GetAllDownloads();
foreach (var download in allDownloads)
{
	Console.WriteLine($"{download.Title}: {download.State} ({download.ProgressPercent}%)");
}
```

## Troubleshooting

### Native Messaging Not Working
```powershell
# Test the native host
& "C:\path\to\SwiftGrab.exe" com.swiftgrab.downloader test
```

### Browser Extension Won't Connect
1. Verify Windows registry entry exists
2. Check extension manifest has `"nativeMessaging"` permission
3. Verify manifest.json points to correct `path`

### Download Failures
1. Check logs: `ILogger<StreamCaptureService>`
2. Verify manifest URL is accessible: `curl -H "headers..." <url>`
3. Check FFmpeg: `ffmpeg -version`

### Decryption Errors
1. Verify EXT-X-KEY URI is accessible
2. Check key size: should be exactly 16 bytes for AES-128
3. Review IV calculation (explicit vs. sequence-based)

## Performance Tips

- **Adjust MaxConcurrentSegments** based on network/CPU:
  - 4-6 for slow networks or high CPU load
  - 12-16 for high-speed connections
  - Test to find sweet spot

- **Use HTTPS** for all URLs (no MitM/proxy issues)

- **Disable re-encoding** when possible (remux mode is much faster)

- **Pre-fetch key files** to avoid blocking on encryption

## Security Notes

✅ **What's Protected**
- AES-128-CBC encryption handled correctly
- Request headers replayed securely (no exposure)
- Manifest URLs validated before use
- Temp files cleaned up even on errors

⚠️ **What's Not**
- DRM-protected streams (HDCP, Widevine) cannot be decrypted
- Downloaded content should respect copyright laws
- Native messaging is local-only (no remote execution risk)

## Future Enhancements

- [ ] Subtitle/CC extraction and burning
- [ ] Resume interrupted downloads (checkpoint segments)
- [ ] Batch queue with priority scheduling
- [ ] Proxy/VPN route support
- [ ] Custom FFmpeg filter chains
- [ ] Direct streaming (pipe to FFmpeg without temp files)
- [ ] Thumbnail extraction
- [ ] Bandwidth/performance metrics

## Contributing

When adding features to StreamCapture:

1. **Follow SwiftGrab conventions**
   - Namespace: `SwiftGrab.Services.StreamCapture`
   - Logging: Use `ILogger<T>`
   - Configuration: Use `IOptions<T>`

2. **Test thoroughly**
   - Unit tests for parsers
   - Integration tests for download pipeline
   - Manual tests with real streams

3. **Document changes**
   - Update XML comments
   - Add to integration guide if needed
   - Log new features in release notes

4. **Error handling**
   - Log exceptions at appropriate level
   - Provide user-friendly error messages
   - Clean up resources on failure

## References

- [RFC 8216 - HTTP Live Streaming](https://tools.ietf.org/html/rfc8216)
- [DASH ISO/IEC 23009-1](https://dashif.org/)
- [Chrome Native Messaging](https://developer.chrome.com/docs/apps/nativeMessaging/)
- [FFmpeg Documentation](https://ffmpeg.org/documentation.html)
- [AES-128-CBC Encryption](https://csrc.nist.gov/publications/detail/sp/800-38a/final)

## License

This module is part of SwiftGrab and follows the same license terms.

---

**Status**: ✅ Production Ready

**Last Updated**: 2026

**Version**: 1.0

