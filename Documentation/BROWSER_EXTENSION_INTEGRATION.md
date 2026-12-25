# SwiftGrab Browser Extension Integration Guide

## Overview

The Stream Sniff Module enables SwiftGrab to capture **HLS (`.m3u8`)** and **DASH (`.mpd`)** streaming segments from any website directly through a Chrome/Edge extension. This guide documents the integration points and testing procedures.

## Architecture

```
┌─────────────────────────────────────────┐
│     Chrome/Edge Browser                 │
│  ┌─────────────────────────────────────┐│
│  │ Browser Extension (Manifest V3)     ││
│  │ ┌─────────────────────────────────┐ ││
│  │ │ background.js (Service Worker)  │ ││
│  │ │ • Intercepts XHR/fetch requests ││ ││
│  │ │ • Parses .m3u8 and .mpd files  ││ ││
│  │ │ • Extracts segment URLs        ││ ││
│  │ │ • Builds StreamCapturePayload  ││ ││
│  │ └─────────────────────────────────┘ ││
│  │ ┌─────────────────────────────────┐ ││
│  │ │ hls_parser.js / dash_parser.js  │ ││
│  │ │ • RFC 8216 HLS parsing          │ ││
│  │ │ • ISO 23009-1 DASH parsing      │ ││
│  │ └─────────────────────────────────┘ ││
│  └─────────────────────────────────────┘│
│           │                              │
│           │ chrome.runtime.connectNative │
│           │ (com.swiftgrab.streamsniff) │
└───────────┼──────────────────────────────┘
			│
			│ Native Messaging (stdio, 4-byte length prefix)
			│
┌───────────▼──────────────────────────────────────────┐
│  SwiftGrab.exe (Windows)                             │
│  ┌──────────────────────────────────────────────────┐│
│  │ NativeMessagingHost.cs                           ││
│  │ • Reads 4-byte length-prefixed JSON from stdin  ││
│  │ • Deserializes StreamCapturePayload             ││
│  │ • Dispatches to StreamCaptureService            ││
│  │ • Writes responses to stdout                    ││
│  └──────────────────────────────────────────────────┘│
│  ┌──────────────────────────────────────────────────┐│
│  │ StreamCaptureService.cs                          ││
│  │ • ExecuteDownloadAsync() pipeline:              ││
│  │   1. Resolve variant playlists (HLS master)    ││
│  │   2. Download segments in parallel             ││
│  │   3. Decrypt AES-128 encrypted segments        ││
│  │   4. Merge with FFmpeg (concat + remux)        ││
│  │   5. Record to DownloadHistoryService          ││
│  └──────────────────────────────────────────────────┘│
│  ┌──────────────────────────────────────────────────┐│
│  │ Integrated Services:                             ││
│  │ • IFFmpegService (segment merge)                 ││
│  │ • IDownloadHistoryService (completion tracking)  ││
│  │ • ISettingsService (output directory)            ││
│  │ • HttpClient with Polly retry/circuit-breaker   ││
│  └──────────────────────────────────────────────────┘│
└──────────────────────────────────────────────────────┘
```

## Integration Points

### 1. **Browser Extension → SwiftGrab (Native Messaging)**

**File:** `SwiftGrab Stream Sniff Module innovation/background.js`

The extension communicates with SwiftGrab using Chrome's Native Messaging protocol:

```javascript
// Send StreamCapturePayload to SwiftGrab
nativePort.postMessage({
  type: "STREAM_CAPTURE",
  payload: {
	streamType: "HLS",          // "HLS" | "DASH"
	manifestUrl: "...",         // Master or media playlist URL
	title: "Video Title",
	duration: 3600,             // seconds (null for live)
	isLive: false,
	selectedVariant: 0,         // Index in variants array
	variants: [...],            // Quality options
	segments: [...],            // Segment metadata
	audioTracks: [...],         // DASH audio tracks (if separate)
	headers: {...},             // Replay headers (auth, cookies)
	outputFormat: "mp4",        // "mp4" | "mkv" | "ts"
	sourceTabUrl: "...",
	timestamp: 1234567890,
	contentProtection: {...}    // DRM detection info
  }
});
```

**Payload Type Definition:** `Models/StreamCapture/StreamModels.cs`

### 2. **SwiftGrab Native Host Message Dispatch**

**File:** `Services/StreamCapture/NativeMessagingHost.cs`

The host reads the above message, validates it, and dispatches to the service:

```csharp
private async Task<object> HandleStreamCaptureAsync(NativeMessage msg)
{
	var payload = msg.Payload?.Deserialize<StreamCapturePayload>(JsonOptions);
	var downloadId = await _captureService.EnqueueStreamDownloadAsync(payload);

	return new {
		type = "STREAM_CAPTURE_QUEUED",
		downloadId = downloadId,
		message = "Stream download queued"
	};
}
```

**Response to Extension:**
```json
{
  "type": "STREAM_CAPTURE_QUEUED",
  "downloadId": "550e8400-e29b-41d4-a716-446655440000",
  "message": "Stream download queued"
}
```

### 3. **SwiftGrab Download Pipeline**

**File:** `Services/StreamCapture/StreamCaptureService.cs`

The service executes the complete download pipeline:

```
1. EnqueueStreamDownloadAsync()
   └─ Creates StreamDownloadItem with Guid ID
   └─ Adds to _downloads ConcurrentDictionary
   └─ Fires background ExecuteDownloadAsync task

2. ExecuteDownloadAsync()
   ├─ Resolve variant (if HLS master)
   ├─ Download segments in parallel
   ├─ Decrypt AES-128 segments
   ├─ Download audio track (DASH)
   └─ Merge with FFmpeg

3. Completion
   └─ Record to DownloadHistoryService
   └─ Mark item.State = Completed
```

### 4. **UI Integration (Innovations Dialog)**

**File:** `Views/InnovationsDialog.xaml.cs`

The dialog displays active stream downloads and provides UI controls:

```csharp
public InnovationsDialog()
{
	InitializeComponent();

	// Resolve IStreamCaptureService from DI
	_streamCaptureService = App.Services?.GetService(typeof(IStreamCaptureService)) 
		as IStreamCaptureService;

	// Refresh timer updates download list
	_refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
	_refreshTimer.Tick += RefreshDownloads_Tick;
}

private void RefreshDownloads_Tick(object? sender, EventArgs e)
{
	var downloads = _streamCaptureService?.GetAllDownloads();
	UpdateDownloadList(downloads);
}
```

## Configuration

### AppSettings Model

**File:** `Models/AppSettings.cs`

Two properties control stream capture behavior:

```csharp
// Stream Capture Settings (Browser Extension HLS/DASH Downloads)
public int StreamCaptureMaxConcurrentSegments { get; set; } = 8;
public int StreamCaptureSegmentTimeoutSeconds { get; set; } = 30;
```

These are applied to `StreamCaptureOptions` during DI registration:

```csharp
// Services/StreamCapture/ServiceCollectionExtensions.cs
services.Configure<StreamCaptureOptions>(config);

// Later, injected as:
private readonly StreamCaptureOptions _options;  // Contains MaxConcurrentSegments, etc.
```

### HttpClient Pipeline

**File:** `Services/StreamCapture/ServiceCollectionExtensions.cs`

The named "StreamCapture" HttpClient is configured with:

- **Timeout:** 60 seconds
- **User-Agent:** Standard browser header
- **Retry Policy:** 3 attempts with exponential backoff (500ms, 1s, 2s)
- **Circuit Breaker:** Breaks after 5 failures for 30 seconds

```csharp
services.AddHttpClient("StreamCapture", client => {
	client.Timeout = TimeSpan.FromSeconds(60);
})
.AddTransientHttpErrorPolicy(p => p.WaitAndRetryAsync(...))
.AddTransientHttpErrorPolicy(p => p.CircuitBreakerAsync(...));
```

## Testing Checklist

### Unit Tests

- [ ] **StreamCapturePayload deserialization** — Verify JSON → object mapping
- [ ] **HLS variant resolution** — Parse master.m3u8, extract media playlists
- [ ] **Segment URL normalization** — Handle relative + absolute URIs
- [ ] **AES-128 decryption** — Key derivation and segment decryption
- [ ] **FFmpeg merge** — Segment concatenation and remux to target format

### Integration Tests

- [ ] **NativeMessagingHost protocol** — 4-byte prefix + JSON round-trip
- [ ] **StreamCaptureService → DownloadHistoryService** — Completion recording
- [ ] **Polly retry/circuit-breaker** — Network failure handling
- [ ] **Parallel segment download** — SemaphoreSlim concurrency limit
- [ ] **Audio-video merge (DASH)** — Separate audio track handling

### Manual Testing

#### Local Testing (Development)

1. **Extension Loading:**
   ```
   Chrome → chrome://extensions → Load unpacked
   → Select: SwiftGrab Stream Sniff Module innovation/extension
   → Note extension ID (needed for native host registration)
   ```

2. **Native Host Registration:**
   ```powershell
   cd SwiftGrab Stream Sniff Module innovation
   .\Install-NativeHost.ps1 -ExtensionId "YOUR_EXTENSION_ID" -InstallPath "C:\path\to\SwiftGrab"
   ```

3. **Test HLS Capture:**
   - Navigate to a streaming site (e.g., YouTube, HLS test site)
   - Extension popup should show detected streams
   - Click "Download" → SwiftGrab receives StreamCapturePayload
   - Monitor `Views/InnovationsDialog` for download progress

4. **Test DASH Capture:**
   - Navigate to Netflix/Prime (if available in test environment)
   - Extension intercepts DASH manifest
   - Verify parallel segment download and audio merge

#### End-to-End Testing

- [ ] **HLS Stream:** YouTube, Twitch, HLS test streams
- [ ] **DASH Stream:** Netflix test, Prime test, DASH test streams
- [ ] **Encrypted Streams:** Verify AES-128 decryption works
- [ ] **Live Streams:** Confirm live HLS/DASH detection and handling
- [ ] **Large Files:** Download >1GB stream to verify parallel efficiency

## Known Limitations

1. **DRM Protection:**
   - Widevine (Netflix, Disney+) — Detected and blocked with warning badge
   - PlayReady — Not supported in extension
   - FairPlay — Not applicable on Windows

2. **Geographic Restrictions:**
   - Server-side geo-blocking still applies (extension cannot bypass)
   - Cookie-based auth is forwarded but may expire mid-download

3. **Platform Support:**
   - Chrome 88+ and Edge 88+ (Manifest V3)
   - Firefox support planned (uses different native messaging API)

## Security Considerations

- **No Code Injection:** Page scripts cannot access extension globals
- **Replay Headers:** Auth headers are forwarded only to segment URLs (same-origin)
- **Timeout Protection:** 60-second timeout prevents hanging requests
- **Circuit Breaker:** Prevents cascading failures during CDN outages
- **User Consent:** No automatic downloads; user must click "Download" button

## Future Enhancements

- [ ] **Subtitle Extraction:** Detect and download `.vtt` subtitle tracks
- [ ] **Codec Support:** Audio-only download, video-only, custom profile selection
- [ ] **Multi-Variant Download:** Batch capture multiple qualities
- [ ] **Firefox Native Messaging:** Support native host via Firefox IPC
- [ ] **Direct Browser Tab Capture:** Native browser WebCodecs API (no segment download)

## Troubleshooting

| Issue | Cause | Solution |
|-------|-------|----------|
| Extension not communicating | Native host not registered | Run `Install-NativeHost.ps1` with correct extension ID |
| 4-byte length prefix error | Protocol mismatch | Verify stdin/stdout in binary mode (NativeMessagingHost.cs) |
| Segments not downloading | Circuit breaker triggered | Check network connectivity; waits 30 seconds before retry |
| FFmpeg merge fails | Missing segments or invalid codec | Check temp directory; verify FFmpeg profile matches format |
| Timeout errors | Segments taking >60s each | Increase `StreamCaptureSegmentTimeoutSeconds` in AppSettings |
| DRM warning appears | Protected stream detected | No workaround; legal note provided to user |

## References

- **Chrome Native Messaging:** https://developer.chrome.com/docs/extensions/mv3/messaging/
- **HLS RFC 8216:** https://tools.ietf.org/html/rfc8216
- **DASH ISO 23009-1:** https://www.iso.org/standard/79274.html
- **FFmpeg Concat:** https://ffmpeg.org/ffmpeg-formats.html#concat
- **Polly Policies:** https://github.com/App-vNext/Polly

---

**Document Version:** 1.0  
**Last Updated:** 2026-04-19  
**Maintainer:** SwiftGrab Development Team
