# Connect SwiftGrab to Chrome or Edge

Install SwiftGrab or start it once. Browser integration must be enabled in Settings. After that the extension can open SwiftGrab by itself.

1. Disable the old SwiftGrab extension. Version 4.6 and later use a fixed Chromium extension ID so the app can verify the request origin. An older unpacked installation may have a different ID.
2. Open `chrome://extensions` or `edge://extensions`. Turn on Developer mode and click **Load unpacked**.
3. Select the repository's `BrowserExtension` directory, or extract `artifacts/SwiftGrab-Extension-4.7.zip` and select the directory containing `manifest.json`. The desktop extension manager can also generate this folder from the executable.
4. Reload existing video tabs. Open the extension popup and check **Connected**. For an existing installation with ID `cakidiboildoikbmbfhkchkkepicbdna`, reload the extension after updating its files.
5. Use the video overlay or the popup to request a quality. SwiftGrab queues it and shows its status in the main list. Use **Video** in the desktop toolbar to choose an exact format from the site's available streams. Clicked magnet links and `.torrent` files also go to SwiftGrab.

## How requests work

The extension uses POST requests to `http://127.0.0.1:19615`. The listener checks the Chromium origin and the host. It accepts a URL, MIME type, quality, title, referring page and a media address the page loaded. The browser cannot supply an output path. The origin check is a browser boundary and does not authenticate other local programs.

If SwiftGrab is closed, the extension starts it through a native messaging helper, waits for the local connection and then sends the request once. SwiftGrab registers the helper `com.swiftgrab.downloader` for the current user under each browser's `NativeMessagingHosts` key on every start. The helper is `SwiftGrab.exe` itself and can only start the application. If the helper is missing, a click opens a `swiftgrab://download` link that carries the whole request. Automatic interception never uses that link.

Ordinary page navigation stays in the browser. For a file download the extension pauses the browser, checks that the file is available without cookies, and cancels the browser download only after SwiftGrab accepts it. Otherwise the browser continues. The extension does not export cookies, so files and videos that need a login are not available to SwiftGrab this way.

## Engines and sound

Each download has a list of engines. When one fails it is stopped completely before the next one starts.

| Download | Order |
| --- | --- |
| File | Several connections, aria2, one connection, curl |
| Video | yt-dlp, updated yt-dlp, the media address the browser saw or the media found on the page |
| Torrent | Built-in client, aria2, built-in client with more patience |

A quality such as 720p means the nearest available size. Picture and sound are always selected together. SwiftGrab checks the finished file with FFprobe, converts sound that common Windows players cannot play in MP4 to AAC, and says so when the source itself has no sound. DRM-protected video cannot be downloaded.

The desktop app uses yt-dlp for video sites. yt-dlp, FFmpeg, aria2 and Deno come with the complete package. SwiftGrab installs any that are missing in the background when it starts. **Settings → Tools** shows and repairs them. A link that turns out to be a web page is tried as a video.

## Checks

Run from the solution directory.

```powershell
node --test SwiftGrab.Tests/extension.test.cjs
dotnet test SwiftGrab.sln -c Release --filter "Category!=Live"
```

The offline tests include a local HTTP listener and two independent torrent clients connected through a loopback tracker. The explicit live check downloads an open-licensed Big Buck Bunny video from YouTube to a temporary folder and verifies the MP4 header. It needs network access and can install yt-dlp on first use.

```powershell
$env:SWIFTGRAB_VIDEO_CHECK = '1'
try {
    dotnet test SwiftGrab.Tests/SwiftGrab.Tests.csproj -c Release --filter Category=Live
} finally {
    Remove-Item Env:SWIFTGRAB_VIDEO_CHECK
}
```
