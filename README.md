# SwiftGrab for Windows

SwiftGrab brings direct downloads, video links and torrents into one Windows desktop queue. Paste a URL, open a torrent file or send a link from a Chromium browser.

![SwiftGrab main window with an empty queue, captured on Windows](docs/main.png)

## Run from source

Use Windows 10 build 19041 or later, the .NET 10 SDK with WPF support and the .NET 10 Desktop Runtime. Run these commands in PowerShell on an x64 PC.

```powershell
git clone --branch swiftgrab-current https://github.com/AIMRAN-ai/SwiftGrab--v4.0.git SwiftGrab
cd SwiftGrab
dotnet run --project .\SwiftGrab.csproj -c Release --no-launch-profile
```

## Start a download

| Source | How to add it |
| --- | --- |
| File or magnet link | Choose **Add URL** and paste the link. |
| Local torrent | Choose **Add Torrent** and select the .torrent file. |
| Video page | Choose **Video**, paste the page URL and select an available format. |
| Chrome or Edge | Enable browser integration in SwiftGrab. In the browser's extensions page, enable developer mode, choose **Load unpacked** and select the BrowserExtension folder. Open the popup to check the connection. |

Video downloads use yt-dlp. Some sites require Node.js or Deno. Merging streams and converting audio may download FFmpeg on first use. Only download content you have permission to save.

The optional browser bridge listens on 127.0.0.1 port 19615. Other local applications can submit requests while it is enabled. See the [browser and video guide](docs/BROWSER-AND-VIDEO.md) for setup and troubleshooting.

## Check a build

```powershell
dotnet test .\SwiftGrab.Tests\SwiftGrab.Tests.csproj -c Release --filter "Category!=Live"
dotnet run --project .\SwiftGrab.csproj -c Release --no-launch-profile -- --check-ui
node --test .\SwiftGrab.Tests\extension.test.cjs
```

The UI check uses a temporary profile and closes automatically. The screenshot above was captured from the running WPF window with that profile. The extension tests require Node.js.

## Project guide

- [Views](Views), [view models](ViewModels) and [styles](Styles) define the desktop interface.
- [Services](Services) contains the download coordinator, torrent client, media tools and browser bridge.
- [BrowserExtension](BrowserExtension) contains the unpacked browser extension.
- [Rust engine](swiftgrab_engine) is a separate Cargo project. The desktop build runs independently.
- [Release instructions](docs/RELEASE.md) cover standalone builds and Windows packaging.
