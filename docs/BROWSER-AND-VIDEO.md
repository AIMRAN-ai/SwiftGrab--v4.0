# Connect SwiftGrab to Chrome or Edge

Start the rebuilt Windows app. Only one SwiftGrab process can own the local browser connection. Browser integration must be enabled in Settings when the application starts.

1. Disable the old SwiftGrab extension. Version 4.6 uses a fixed Chromium extension ID so the app can verify the request origin. An older unpacked installation may have a different ID.
2. Open `chrome://extensions` or `edge://extensions`. Turn on Developer mode and click **Load unpacked**.
3. Select the repository's `BrowserExtension` directory, or extract `artifacts/SwiftGrab-Extension-4.6.zip` and select the directory containing `manifest.json`. The desktop extension manager can also generate this folder from the executable.
4. Reload existing video tabs. Open the extension popup and check **Connected**. For an existing installation with ID `cakidiboildoikbmbfhkchkkepicbdna`, reload the extension after updating its files.
5. Use the video overlay or the popup to request a quality. SwiftGrab queues it and shows its status in the main list. Use **Video** in the desktop toolbar to choose an exact format from the site's available streams. Use **Add URL** for magnets and torrent URLs, or **Add Torrent** for a local file.

## How requests work

The extension uses POST requests to `http://127.0.0.1:19615`. The listener checks the Chromium origin and the host. It accepts a URL, MIME type and optional quality. The browser cannot supply an output path. The origin check is a browser boundary and does not authenticate other local programs. This connection does not require a native messaging host or registry edits.

Ordinary page navigation stays in the browser. Automatic download interception waits for acceptance from the desktop queue before canceling the browser download. Acceptance confirms only that the job was added. If a site needs an authenticated session, leave automatic interception off and use the browser. The extension does not export cookies.

The desktop app uses yt-dlp for video sites. It enables an installed Node runtime alongside yt-dlp's standard runtime support. Use a current Node installation on PATH or a supported Deno installation and restart the app after installation. Merging separate streams and converting to MP3 can trigger a first-use FFmpeg download. An HTML response fails the file job with a message. For an unknown video site, try its page URL in **Video**.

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
