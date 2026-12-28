# SwiftGrab Browser Extension

Sends downloads, videos and torrents from Chrome, Edge, Brave and other Chromium browsers to SwiftGrab.

## Install

1. Install SwiftGrab, or start `SwiftGrab.exe` once. This lets the browser open SwiftGrab later.
2. Open `chrome://extensions` or `edge://extensions` and turn on **Developer mode**.
3. Choose **Load unpacked** and select this folder. Browsers do not let other programs do this step.
4. Reload pages that were already open.

If you move `SwiftGrab.exe`, start it once from the new place.

## Use

- **Videos:** point at a video and click the green button. SwiftGrab opens and downloads the quality shown on it. The small arrow offers other qualities, MP3 and M4A. Change the default in the popup settings.
- **Files:** click a download as usual. The browser waits until SwiftGrab accepts it.
- **Torrents:** click a magnet link or a `.torrent` file.
- **Anything else:** right-click a link, video, picture or page, or use the popup.

## When something stays in the browser

SwiftGrab never receives your cookies. The extension first checks that a file is available without them. Files behind a login therefore continue in the browser. Ordinary downloads also continue there when SwiftGrab cannot start.

## Troubleshooting

- **SwiftGrab does not open:** start it once by hand, then try again. Its browser integration setting must be on.
- **The browser asks whether to open SwiftGrab:** the helper was not found and the extension used a `swiftgrab://` link instead. Allow it. Starting SwiftGrab once restores the helper.
- **The Microsoft Store (MSIX) package** cannot register the helper, so it always uses the `swiftgrab://` link.
