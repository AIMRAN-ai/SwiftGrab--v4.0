# SwiftGrab for Windows

Build from the directory containing `SwiftGrab.sln`. Use a Windows SDK and an SDK that can target .NET 10 with WPF. The project targets Windows 10 version 2004 (build 19041) or newer. Normal builds and tests use the installed .NET 10 Desktop Runtime. Published self-contained releases include the runtime.

## Verify a checkout

```powershell
dotnet test .\SwiftGrab.sln -c Release
if ($LASTEXITCODE) { throw "Tests failed" }
dotnet run --project .\SwiftGrab.csproj -c Release --no-build -- --check-ui
if ($LASTEXITCODE) { throw "Window initialization failed" }
```

The UI check uses a temporary profile. It constructs the URL, file, video, progress, batch and settings windows, renders the main window, then exits. Startup exceptions are recorded in `%TEMP%\SwiftGrab_crash.log`.

The tests include a loopback HTTP server, malformed range responses, cancellation and retry, saved history, real MonoTorrent metadata and local piece verification, magnet parsing, extension extraction, and simulated yt-dlp processes. They do not rely on external video sites or public peers.

## Build the complete package

```powershell
.\build\Build-Complete-Package.ps1
```

This publishes the application, downloads yt-dlp, FFmpeg, Deno and aria2 with checksum verification, and adds the browser extension. It creates these files under `artifacts`:

- `SwiftGrab-<version>-win-x64-portable.zip`, a folder that runs without installation
- `SwiftGrab-Extension-<version>.zip`
- `installer\SwiftGrabSetup-<version>-win-x64.exe`, when Inno Setup 6.3 or newer is installed

The installer needs no administrator rights. It runs `SwiftGrab.exe --register-browser`, and `--unregister-browser` on removal. The files are not code-signed, so Windows SmartScreen can warn about them.

The **Windows build** workflow in GitHub Actions runs the same script, tests with the packaged tools, installs and removes the result, and offers the files as run artifacts. To publish a release, set the version in `SwiftGrab.csproj` and push a matching tag such as `v4.0.0`, or publish a release with that new tag on GitHub. The workflow then attaches the tested files and their SHA-256 values to a GitHub release. Only x64 is packaged, because the tools are x64.

## Publish the standalone EXE

```powershell
dotnet publish .\SwiftGrab.csproj -c Release -r win-x64 --self-contained true -p:PublishProfile=SwiftGrab-Exe-win-x64
if ($LASTEXITCODE) { throw "Publish failed" }
$folder = Resolve-Path .\artifacts\publish\exe\win-x64
$check = Start-Process -FilePath "$folder\SwiftGrab.exe" -ArgumentList '--check-ui' -WindowStyle Hidden -Wait -PassThru
if ($check.ExitCode) { throw "Published UI check failed" }
```

Distribute `artifacts\publish\exe\win-x64\SwiftGrab.exe`. For ARM64, replace both instances of `win-x64` in the publish command with `win-arm64` and test on ARM64 hardware. The media tool installer currently downloads Windows x64 tools, so ARM64 systems need x64 emulation for those binaries.

## Package for Windows

The version comes from `SwiftGrab.csproj`. Update the manifest identity and publisher before distribution if your certificate uses a different subject. The script copies the published files and logo assets to a fresh staging directory and uses the Windows SDK MakeAppx tool. It checks the package for the manifest, block map and executable.

```powershell
.\build\Build-MSIX.ps1 -PublishDirectory .\artifacts\publish\exe\win-x64
```

Without `-PublishDirectory`, the script publishes a fresh self-contained folder. `build\Build-Complete-MSIX.ps1` forwards to the same builder. The MSIX profile also runs the builder after publishing.

The default output under `artifacts\msix` is unsigned. For installation, use `-CertificateThumbprint` with an existing trusted code-signing certificate that matches the publisher. The builder never installs certificates or changes trust settings. Check protocol and file associations after installation.

For an optional Inno Setup installer, install Inno Setup 6.3 or newer, then run `.\build\Build-Installer.ps1`. Output goes to `artifacts\installer`. The installer uses the checked-in wizard graphics and offers explicit protocol and torrent association tasks.

## Runtime checks

- Enter a direct HTTP URL, then pause, resume, cancel and retry. A completed HTTP file is promoted from a job-specific partial file only after all writes finish. A server without range support restarts at byte zero.
- Use **Video** for a supported page. Test a combined stream, separate video and audio tracks, and an audio-only selection. Tools are used from `%LOCALAPPDATA%\SwiftGrab\tools` first, then from the `tools` folder beside `SwiftGrab.exe`. Missing tools are installed when SwiftGrab starts. Use **Settings → Tools** to diagnose or reinstall them.
- Open a permitted local torrent, a torrent URL and a magnet with a known seeder. Check progress, pause, resume, completion and the output folder. The manager removes the torrent from the engine on completion and keeps the payload. It does not continue seeding.
- Close and reopen SwiftGrab. Check pending, failed and interrupted jobs in `%LOCALAPPDATA%\SwiftGrab\download_history.json`. HTTP offsets are reused only when the partial length, entity validator and segment layout agree. Credentials entered in the URL dialog are kept in memory.
- Check the packaged extension folder through the browser extension dialog. With SwiftGrab closed, click a video button, a file and a magnet link. SwiftGrab must open and start each one. The MSIX package cannot register the native messaging helper, so there the browser asks before it opens the `swiftgrab://` link.

## Build hygiene

`bin`, `obj`, and `artifacts` are generated. The `build` directory contains source scripts and installer assets. Keep Git worktrees, design notes and user downloads separate from build cleanup. Run a clean rebuild if switching from an older release that placed the self-contained runtime next to a framework-dependent executable. The standard desktop download path uses the managed HTTP coordinator. The Rust crate is separate and is not required for these packages.
