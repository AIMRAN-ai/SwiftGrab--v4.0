# SwiftGrab repair notes

## What failed

| Area | Failure | Change |
| --- | --- | --- |
| Startup | WPF tried to construct a window that required a view model. Several dependency registrations referenced private constructors, and the theme lacked its backdrop service. | The application validates the service graph, resolves the main window and loads shared styles before showing it. The torrent engine is created on first use. |
| Dialogs | The Add URL and Settings headers depended on an unloaded dictionary. Settings nested event triggers inside a collection of setters. | The application loads the header styles. Hover animations now belong to the template trigger collection. |
| Download control | Background jobs remained registered after ending. Some buttons changed only the label. Retry sent videos and torrents through HTTP. | A single manager owns each job's cancellation token, completion and route. The list and progress window use the same manager. The queue refills as jobs end. |
| HTTP | An unsuccessful segment could count as a completed transfer. A server ignoring ranges could write an entire response at a segment offset. | The managed coordinator checks an actual range response, validates every bounded GET, waits for all writers and promotes a separate partial file on success. |
| Video | Extraction depended on downloading the entire FFmpeg archive. Some selections lost their audio track. Unrelated partial files could be selected as output. | Metadata requests need only yt-dlp. Each job has its own progress events, keeps the selected stream IDs, and uses FFmpeg for merging and MP3 extraction. The output check accepts only known media extensions. |
| Torrents | Local files became inert queue entries, and magnet URLs reached the HTTP validation path. | Local files, HTTP torrent URLs and magnets are routed to MonoTorrent. A finished or stopped job releases the hash while retaining the payload. Private torrent files do not receive extra public trackers. |
| History | The app treated all history entries as completed captures. | History stores transfer type, status, format selection, target directory and HTTP segment offsets. Interrupted work returns as paused and eligible transfers honor the startup resume setting. |
| Packaging | Publish profiles targeted .NET 8, the app targeted .NET 10, and a regular publish could be mistaken for a successful MSIX build. | The project supplies the target framework. Standalone builds use explicit runtime identifiers. MakeAppx packs a staged manifest and the builder inspects the finished package. |
| Cleanup | Old runtime files in the build directory could cause a framework-dependent launch to look for .NET in the application folder. | Self-contained build output has its own directory. The project excludes build artifacts, Rust build outputs, test sources and nested worktrees from default item discovery. |

## Design boundaries

The WPF view model owns the visible collection and saves history. `DownloadManager` owns running work and dispatches by `DownloadKind`. HTTP uses `DownloadCoordinator` and `SegmentDownloader`. Video metadata and transfer commands use `YtDlpService` with a shared `ToolsManager`. Torrent work goes through `TorrentDownloadService` and its single engine. The separate Rust crate is outside this desktop path.

The project deliberately keeps the older capture and browser integration services separate. Restoring a browser's native messaging host and installing browser-specific IDs are outside the validated download paths. The packaged extension resources can be extracted without a source checkout.

## Limits to check before distribution

- Validate site-specific video access and FFmpeg conversion with media you can download. Direct MP4 retrieval does not establish that a particular streaming service will provide playable formats.
- Verify peer transfer with a permitted torrent and a known seeder. Local piece validation tests do not depend on DHT, public trackers, NAT or external peers.
- Validate signed MSIX installation, upgrade, uninstall and default application associations on a separate Windows profile. The build does not create or trust certificates.
- Test ARM64 on the target device and run the Inno Setup builder on a machine with ISCC installed.
- See [the release guide](RELEASE.md) for reproducible commands and output locations.
