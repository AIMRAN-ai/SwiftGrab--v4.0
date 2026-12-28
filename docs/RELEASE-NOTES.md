## Download

- **`SwiftGrabSetup-4.0.0-win-x64.exe`**: installer. No administrator rights needed.
- **`SwiftGrab-4.0.0-win-x64-portable.zip`**: runs without installation. Unpack everything and start `SwiftGrab.exe`.
- `SwiftGrab-Extension-4.7.zip`: the browser extension alone. The two packages above already include it.

Both packages include yt-dlp, FFmpeg, aria2 and Deno. They need 64-bit Windows 10 version 2004 or newer. The files are not code-signed, so Windows SmartScreen may show a warning. `SHA256SUMS.txt` lists their checksums.

## Add the browser extension

Open `chrome://extensions` or `edge://extensions`, turn on **Developer mode**, choose **Load unpacked** and select the `BrowserExtension` folder. The installer puts it in `%LOCALAPPDATA%\Programs\SwiftGrab\BrowserExtension`.

## What is new

- Click a video, file or magnet link in the browser. SwiftGrab opens by itself and starts the download.
- Videos are saved with sound in every quality from 144p to 8K, or as MP3 or M4A.
- If a download engine fails, it stops and the next one takes over. This covers files, videos and torrents.
- Missing tools install themselves in the background.
- Only one copy of SwiftGrab runs. Later links go to the open window.

## Limits

- The extension never shares your cookies. Files behind a login stay in the browser.
- DRM-protected video cannot be downloaded.
- Automated tests ran on Windows with local test servers. YouTube blocks such servers, so downloads from YouTube were not verified automatically.
