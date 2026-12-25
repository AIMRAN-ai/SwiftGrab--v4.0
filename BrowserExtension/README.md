# SwiftGrab Browser Extension

This extension integrates SwiftGrab with Chrome and Edge browsers to automatically capture and accelerate downloads.

## Installation

### Step 1: Load the Extension

**For Chrome:**
1. Open `chrome://extensions/`
2. Enable "Developer mode" (toggle in top right)
3. Click "Load unpacked"
4. Select this `BrowserExtension` folder
5. Note the **Extension ID** (shown under the extension name)

**For Edge:**
1. Open `edge://extensions/`
2. Enable "Developer mode" (toggle in left sidebar)
3. Click "Load unpacked"
4. Select this `BrowserExtension` folder
5. Note the **Extension ID**

### Step 2: Register Native Messaging Host

Run SwiftGrab with these commands to register the native host:

**For Chrome:**
```
SwiftGrab.exe --register-native-host chrome YOUR_EXTENSION_ID
```

**For Edge:**
```
SwiftGrab.exe --register-native-host edge YOUR_EXTENSION_ID
```

Replace `YOUR_EXTENSION_ID` with the ID from Step 1.

### Step 3: Register URL Protocol (Optional)

To enable "Download with SwiftGrab" context menu and `swiftgrab://` URLs:

```
SwiftGrab.exe --register-protocol
```

This may require administrator privileges.

## How It Works

1. When you start a download in the browser, the extension intercepts it
2. Large files (1MB+) with common extensions are sent to SwiftGrab
3. SwiftGrab accelerates the download using multiple connections
4. Small files continue downloading normally in the browser

## Supported File Types

- **Archives:** .zip, .rar, .7z, .tar, .gz
- **Executables:** .exe, .msi, .dmg, .pkg
- **Video:** .mp4, .mkv, .avi, .mov, .wmv
- **Audio:** .mp3, .flac, .wav, .aac
- **Documents:** .pdf, .doc, .docx, .xls, .xlsx
- **Disk Images:** .iso, .img, .bin

## Troubleshooting

### Extension not intercepting downloads
- Make sure the extension is enabled
- Check that the native host is registered
- Look for errors in `chrome://extensions/` or browser console

### Native messaging errors
- Verify the native host manifest path is correct
- Check that SwiftGrab.exe is in the expected location
- Run `SwiftGrab.exe --native-host` manually to test

### Protocol URLs not working
- Run the protocol registration with administrator privileges
- Check Windows Registry: `HKEY_CLASSES_ROOT\swiftgrab`
