#define MyAppName        "SwiftGrab"
#ifndef MyAppVersion
#define MyAppVersion "4.0.0"
#endif
#ifndef Platform
#define Platform "win-x64"
#endif
#ifndef PublishDir
#define PublishDir "..\..\artifacts\publish\installer\win-x64"
#endif
#define MyAppPublisher   "ABDULLAH IMRAN"
#define MyAppURL         "https://github.com/abdullahimran/swiftgrab"
#define MyAppExeName     "SwiftGrab.exe"
#define MyAppCopyright   "Copyright (c) 2025 ABDULLAH IMRAN"
#define MyAppDescription "SwiftGrab Download Manager"
#define MyAppMutex       "SwiftGrab_SingleInstance_A1B2C3D4"

[Setup]
; App identity — MUST remain stable across upgrades
AppId={{A1B2C3D4-E5F6-7890-ABCD-EF1234567890}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
AppCopyright={#MyAppCopyright}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
PrivilegesRequired=lowest
AppMutex={#MyAppMutex}
OutputDir=..\..\artifacts\installer
OutputBaseFilename=SwiftGrabSetup-{#MyAppVersion}-{#Platform}
#if Platform == "win-arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
SetupIconFile=..\..\Assets\icon.ico
WizardStyle=modern
WizardImageFile=WizardImage.bmp
WizardSmallImageFile=WizardSmallImage.bmp
Compression=lzma2
SolidCompression=yes
ChangesAssociations=yes
MinVersion=10.0.19041
; Version info embedded in the setup EXE
VersionInfoVersion={#MyAppVersion}.0
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription=Setup - {#MyAppDescription}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoCopyright={#MyAppCopyright}

[Tasks]
; Desktop shortcut
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

; Other programs may already handle these. Browser integration needs neither.
Name: "registermagnet";   Description: "Register magnet: link handler (torrent)"; GroupDescription: "Integration:"; Flags: unchecked
Name: "registertorrent";  Description: "Associate .torrent files with {#MyAppName}"; GroupDescription: "Integration:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\BrowserExtension\*"; DestDir: "{app}\BrowserExtension"; Excludes: "*.ps1,*.svg"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "{#MyAppDescription}"; IconFilename: "{app}\{#MyAppExeName}"
Name: "{group}\{#MyAppName} Website"; Filename: "{#MyAppURL}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Comment: "{#MyAppDescription}"; IconFilename: "{app}\{#MyAppExeName}"

[Registry]
; ── magnet: protocol handler ──
Root: HKCU; Subkey: "Software\Classes\magnet"; ValueType: string; ValueName: ""; ValueData: "Magnet Link"; Tasks: registermagnet; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\magnet"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""; Tasks: registermagnet
Root: HKCU; Subkey: "Software\Classes\magnet\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: registermagnet
Root: HKCU; Subkey: "Software\Classes\magnet\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: registermagnet

; ── .torrent file association ──
Root: HKCU; Subkey: "Software\Classes\.torrent"; ValueType: string; ValueName: ""; ValueData: "SwiftGrab.TorrentFile"; Tasks: registertorrent; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\SwiftGrab.TorrentFile"; ValueType: string; ValueName: ""; ValueData: "BitTorrent File"; Tasks: registertorrent; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\SwiftGrab.TorrentFile\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: registertorrent
Root: HKCU; Subkey: "Software\Classes\SwiftGrab.TorrentFile\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: registertorrent

[InstallDelete]
; Files of an older extension must not stay beside the new ones.
Type: filesandordirs; Name: "{app}\BrowserExtension"

[Run]
; Lets the extension start SwiftGrab, and registers swiftgrab:// links.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--register-browser"; StatusMsg: "Connecting browsers..."; Flags: runhidden
Filename: "{app}\START-HERE.txt"; Description: "Show how to add the browser extension"; Flags: postinstall shellexec skipifsilent skipifdoesntexist nowait
Filename: "{app}\BrowserExtension"; Description: "Open the extension folder"; Flags: postinstall shellexec skipifsilent nowait unchecked
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--unregister-browser"; Flags: runhidden; RunOnceId: "UnregisterBrowser"
