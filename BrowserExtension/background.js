// SwiftGrab Browser Extension - Download & Video Interceptor
// Works with Chrome, Edge, and other Chromium browsers
// Supports: Direct downloads, YouTube, HLS/M3U8, DASH/MPD
const BRIDGE_URL = "http://127.0.0.1:19615";

// Extension settings (loaded from storage)
let extensionSettings = {
    autoIntercept: true,
    minFileSize: 0 // MB — 0 means intercept all files by default
};

// Track if SwiftGrab is connected (checked periodically)
let swiftGrabConnected = false;

// Current icon style synced from the app (aqua|sunset|cosmic|classic)
let currentIconStyle = 'aqua';

// Comprehensive file extensions to intercept — SwiftGrab handles ALL downloadable content
const INTERCEPT_EXTENSIONS = [
    // Archives & compressed
    '.zip', '.rar', '.7z', '.tar', '.gz', '.bz2', '.xz', '.zst', '.lz', '.lzma',
    '.tar.gz', '.tar.bz2', '.tar.xz', '.tgz', '.tbz2', '.cab', '.arj', '.lzh',
    // Executables & installers
    '.exe', '.msi', '.msix', '.appx', '.dmg', '.pkg', '.deb', '.rpm', '.appimage',
    '.snap', '.flatpak', '.run', '.bin', '.sh', '.bat', '.cmd',
    // Video — all formats including 4K/8K containers
    '.mp4', '.mkv', '.avi', '.mov', '.wmv', '.flv', '.webm', '.m4v', '.mpg', '.mpeg',
    '.ts', '.m2ts', '.mts', '.vob', '.ogv', '.3gp', '.3g2', '.f4v', '.asf',
    '.divx', '.rm', '.rmvb', '.hevc', '.av1',
    // Audio — all formats including hi-res
    '.mp3', '.flac', '.wav', '.aac', '.ogg', '.wma', '.m4a', '.opus', '.alac',
    '.ape', '.aiff', '.dsf', '.dff', '.mka', '.wv', '.tak', '.tta',
    // Documents & eBooks
    '.pdf', '.doc', '.docx', '.xls', '.xlsx', '.ppt', '.pptx', '.odt', '.ods',
    '.epub', '.mobi', '.azw3', '.djvu', '.cbr', '.cbz',
    // Disk images & VM
    '.iso', '.img', '.vmdk', '.vhd', '.vhdx', '.qcow2', '.ova', '.ovf',
    // Mobile & apps
    '.apk', '.aab', '.ipa', '.xapk',
    // Torrents & magnets
    '.torrent',
    // Fonts
    '.ttf', '.otf', '.woff', '.woff2',
    // Data & databases
    '.sql', '.db', '.sqlite', '.csv', '.json', '.xml', '.yaml', '.yml',
    // Game / large assets
    '.unity3d', '.unitypackage', '.asset',
    // Generic large files
    '.dat', '.bin', '.pak', '.bak'
];

// Video hosting patterns
const VIDEO_PATTERNS = [
    /youtube(?:-nocookie)?\.com\/(watch|embed|live|shorts)/i,
    /youtu\.be\//i,
    /vimeo\.com\/\d+/i,
    /dailymotion\.com\/video/i,
    /facebook\.com\/.*\/videos/i,
    /twitter\.com\/.*\/status.*video/i,
    /instagram\.com\/.*\/p\//i,
    /tiktok\.com\/@.*\/video/i,
    /twitch\.tv\/videos/i
];

// Captured video streams on current pages
const capturedStreams = new Map();

// ── Initialization ──────────────────────────────────────────────

// Load settings from storage on startup
const settingsReady = chrome.storage.sync.get('settings').then(({settings}) => {
    Object.assign(extensionSettings, settings);
});

// Check SwiftGrab connection status with adaptive polling
let connectionCheckInterval = 15000; // Start at 15 seconds
const MIN_CHECK_INTERVAL = 5000;     // 5s when connected (fast sync)
const MAX_CHECK_INTERVAL = 60000;    // 60s when disconnected (reduce noise)

// Current app telemetry received from AI engine
let appTelemetry = {
    systemHealth: 100,
    networkQuality: 100,
    isAcceptingDownloads: true,
    healthSummary: 'healthy',
    recommendedPollInterval: 5000
};

async function checkConnection() {
    try {
        const data = await bridgeFetch('/api/ping');
        const wasConnected = swiftGrabConnected;
        swiftGrabConnected = data && data.status === 'ok';

        // Adaptive polling: use AI-recommended interval when connected
        if (swiftGrabConnected) {
            swiftGrabConnected = false;
            swiftGrabConnected = false;
            // Sync AI telemetry from the app
            if (data.systemHealth !== undefined) {
                appTelemetry.systemHealth = data.systemHealth;
                appTelemetry.networkQuality = data.networkQuality || 100;
                appTelemetry.isAcceptingDownloads = data.isAcceptingDownloads !== false;
                appTelemetry.healthSummary = data.healthSummary || 'healthy';
            }

            // Use AI-recommended poll interval, or default
            connectionCheckInterval = data.recommendedPollInterval || MIN_CHECK_INTERVAL;

            // Sync extension icon with app's selected icon style
            if (data.iconStyle && data.iconStyle !== currentIconStyle) {
                applyExtensionIcon(data.iconStyle);
            }

            // Update badge based on app health
            if (appTelemetry.healthSummary === 'critical') {
                chrome.action.setBadgeText({ text: '⚠' });
                chrome.action.setBadgeBackgroundColor({ color: '#F59E0B' });
            } else {
                chrome.action.setBadgeText({ text: '' });
            }
        }

        // Log connection state changes
        if (swiftGrabConnected !== wasConnected) {
            console.log(`SwiftGrab: Connection ${swiftGrabConnected ? 'established ✓' : 'lost ✗'}`);
            // Update extension icon badge
            chrome.action.setBadgeText({ text: swiftGrabConnected ? '' : '!' });
            chrome.action.setBadgeBackgroundColor({ color: '#EF4444' });
        }
    } catch (e) {
        if (swiftGrabConnected) {
            console.log('SwiftGrab: Connection lost');
            chrome.action.setBadgeText({ text: '!' });
            chrome.action.setBadgeBackgroundColor({ color: '#EF4444' });
        }
    }

    setTimeout(checkConnection, connectionCheckInterval);
}

// Initial connection check
checkConnection();


// ── Extension Icon Sync ─────────────────────────────────────────

// Valid icon styles that have sized PNGs in icons/
const VALID_ICON_STYLES = ['aqua', 'sunset', 'cosmic', 'classic'];

/**
 * Switches the extension toolbar icon to match the app's selected icon style.
 * Uses sized PNGs: icons/icon_{style}_{size}.png
 */
function applyExtensionIcon(style) {
    if (!VALID_ICON_STYLES.includes(style)) {
        console.warn('SwiftGrab: Unknown icon style:', style);
        return;
    }

    currentIconStyle = style;
    chrome.storage.local.set({ iconStyle: style });

    const iconPaths = {
        16:  `icons/icon_${style}_16.png`,
        32:  `icons/icon_${style}_32.png`,
        48:  `icons/icon_${style}_48.png`,
        128: `icons/icon_${style}_128.png`
    };

    chrome.action.setIcon({ path: iconPaths }, () => {
        if (chrome.runtime.lastError) {
            console.error('SwiftGrab: Failed to set icon:', chrome.runtime.lastError.message);
        } else {
            console.log(`SwiftGrab: Icon switched to ${style}`);
        }
    });
}

// Restore icon style from storage on startup
chrome.storage.local.get('iconStyle', (result) => {
    if (result.iconStyle && VALID_ICON_STYLES.includes(result.iconStyle)) {
        applyExtensionIcon(result.iconStyle);
    }
});

// POST supplies the extension origin. Never retry a job after an ambiguous response.
async function bridgeFetch(endpoint, body = {}) {
    const response = await fetch(BRIDGE_URL + endpoint, {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body), signal: AbortSignal.timeout(6000),
        redirect: 'error', credentials: 'omit'
    });
    if (!response.ok) throw new Error('SwiftGrab connection failed');
    return response.json();
}

async function sendToSwiftGrab(message) {
    const url = message.url || message.pageUrl;
    const video = message.type === 'video' || isVideoPage(url) || isStreamingManifest(url);
    const reply = await bridgeFetch(video ? '/api/video' : '/api/download', {
        url, quality: message.quality, mime: message.mime
    });
    if (reply.status !== 'ok') throw new Error(reply.message || 'Download not accepted');
    return reply;
}

// ── Download Interception ───────────────────────────────────────

// MIME types that indicate downloadable content
const INTERCEPT_MIME_TYPES = [
    'application/octet-stream', 'application/zip', 'application/x-rar-compressed',
    'application/x-7z-compressed', 'application/gzip', 'application/x-tar',
    'application/x-bzip2', 'application/pdf', 'application/x-msdownload',
    'application/x-msi', 'application/vnd.android.package-archive',
    'application/x-iso9660-image', 'application/x-apple-diskimage',
    'application/x-debian-package', 'application/x-rpm',
    'video/', 'audio/', 'application/x-bittorrent',
    'application/vnd.openxmlformats', 'application/msword',
    'application/vnd.ms-excel', 'application/vnd.ms-powerpoint'
];

// Check if a URL should be intercepted — SwiftGrab takes priority over the browser downloader
function shouldIntercept(url, fileSize, mime) {
    if (!extensionSettings.autoIntercept || !/^https?:/i.test(url)) {
        return false;
    }

    // Skip browser internal URLs and blob/data URLs
    if (/^(chrome|edge|about|chrome-extension|brave|opera|vivaldi|data|blob):/i.test(url)) {
        return false;
    }

    // NEVER intercept HTML pages — this is the critical fix
    if (mime) {
        const lowerMime = mime.toLowerCase();
        if (lowerMime.startsWith('text/html') || lowerMime === 'text/html') {
            return false;
        }
    }

    if (mime === 'application/x-bittorrent' || /\.torrent(?:[?#]|$)/i.test(url)) return true;
    if (fileSize > 0 && fileSize < (extensionSettings.minFileSize ?? 0) * 1048576) return false;
    const urlPath = url.split('?')[0].split('#')[0];
    const lastSegment = urlPath.split('/').pop() || '';
    const hasFileExtension = lastSegment.includes('.') && !lastSegment.endsWith('/');
    const knownExtension = INTERCEPT_EXTENSIONS.some(ext => {
        const urlPathClean = urlPath.toLowerCase();
        return urlPathClean.endsWith(ext) || urlPathClean.includes(ext + '/');
    });

    // If the URL has no known downloadable file extension, do NOT intercept
    if (!hasFileExtension && !knownExtension) {
        // Only intercept if MIME type explicitly matches downloadable content
        if (mime) {
            const lowerMime = mime.toLowerCase();
            for (const mimePattern of INTERCEPT_MIME_TYPES) {
                if (lowerMime.startsWith(mimePattern) || lowerMime === mimePattern) {
                    return true;
                }
            }
        }
        return false;
    }

    // Check file extension — comprehensive match against known extensions
    if (knownExtension) {
        return true;
    }

    // Check MIME type for downloadable content
    if (mime) {
        const lowerMime = mime.toLowerCase();
        for (const mimePattern of INTERCEPT_MIME_TYPES) {
            if (lowerMime.startsWith(mimePattern) || lowerMime === mimePattern) {
                return true;
            }
        }
    }

    // Check for content-disposition attachment indicators in URL
    if (/download|attachment|[?&]dl=|export=download/i.test(url)) {
        return true;
    }

    return false;
}

// Check if URL is a video page
function isVideoPage(url) {
    return VIDEO_PATTERNS.some(pattern => pattern.test(url));
}

// Check if URL is a streaming manifest
function isStreamingManifest(url) {
    const lowerUrl = url.toLowerCase();
    return lowerUrl.includes('.m3u8') || lowerUrl.includes('.mpd') || 
           lowerUrl.includes('/manifest') || lowerUrl.includes('master.m3u8');
}

function sendVideoRequest(info) {
    const source = [info.iframeSrc, info.src, info.url, info.pageUrl].find(value => /^https?:/i.test(value));
    const url = isVideoPage(info.pageUrl || '') ? info.pageUrl : source;
    const quality = ({ '8K': '4320p', '4K': '2160p', '2K': '1440p' })[info.quality] || info.quality;
    return sendToSwiftGrab({ type: 'video', url, quality });
}
// ── DOWNLOAD INTERCEPTION: onCreated — intercepts actual file downloads after MIME is known ──
chrome.downloads.onCreated.addListener(async (downloadItem) => {
    await settingsReady;
    const url = downloadItem.finalUrl || downloadItem.url;
    const fileSize = downloadItem.totalBytes || downloadItem.fileSize || 0;
    const mime = downloadItem.mime || '';

    // Check if we should intercept (MIME type is reliable here)
    if (!shouldIntercept(url, fileSize, mime)) {
        return;
    }

    try {
        const response = await sendToSwiftGrab({url, mime});

        if (response && response.status === 'ok') {
            try {
                await chrome.downloads.cancel(downloadItem.id);
                console.log('SwiftGrab: Browser download canceled, SwiftGrab handling it');
            } catch (e) {
                console.error('SwiftGrab: Failed to cancel browser download:', e);
            }
        }
    } catch (error) {
        console.error('SwiftGrab: Interception failed:', error);
    }
});

// Listen for web requests to capture streaming manifests
chrome.webRequest.onBeforeRequest.addListener(
    (details) => {
        if (isStreamingManifest(details.url)) {
            console.log('SwiftGrab: Captured streaming manifest:', details.url);

            // Store by tab ID
            if (!capturedStreams.has(details.tabId)) {
                capturedStreams.set(details.tabId, []);
            }
            const streams = capturedStreams.get(details.tabId);
            if (streams.some(stream => stream.url === details.url)) return;
            if (streams.length >= 20) streams.shift();
            streams.push({
                url: details.url,
                type: details.url.includes('.m3u8') ? 'hls' : 'dash',
                timestamp: Date.now()
            });
        }
    },
    { urls: ["<all_urls>"] },
    []
);

// Clean up captured streams when tab is closed
chrome.tabs.onUpdated.addListener((id, change) => {
    if (change.url) capturedStreams.delete(id);
});
chrome.tabs.onRemoved.addListener((tabId) => {
    capturedStreams.delete(tabId);
});

// Handle messages from content scripts or popup
chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
    // Get video streams for current tab
    if (message.action === 'getVideoStreams' || message.type === 'getVideoStreams') {
        const tabId = sender.tab?.id || message.tabId;
        const streams = capturedStreams.get(tabId) || [];
        sendResponse({ streams });
        return true;
    }

    // Get page videos for popup
    if (message.type === 'getPageVideos') {
        const streams = capturedStreams.get(message.tabId) || [];
        const videos = streams.map((stream, index) => ({
            title: `Video ${index + 1}`,
            url: stream.url,
            type: stream.type,
            hlsUrl: stream.type === 'hls' ? stream.url : '',
            dashUrl: stream.type === 'dash' ? stream.url : ''
        }));
        sendResponse({ videos });
        return true;
    }

    // Download video with quality
    if (message.action === 'downloadVideo') {
        sendVideoRequest(message.videoInfo)
            .then(response => sendResponse({ success: true, response }))
            .catch(error => sendResponse({ success: false, error: error.message }));
        return true;
    }

    // Settings changed notification - update local settings
    if (message.type === 'settingsChanged') {
        extensionSettings = { ...extensionSettings, ...message.settings };
        chrome.storage.sync.set({ settings: message.settings });
        sendResponse({status: 'ok'});
    }

    // Ping from popup to check connection (routed through HTTP bridge)
    if (message.type === 'ping') {
        bridgeFetch('/api/ping')
            .then(response => sendResponse(response))
            .catch(() => sendResponse({ status: 'error' }));
        return true;
    }

    // Get recent downloads
    if (message.type === 'getRecentDownloads') {
        bridgeFetch('/api/recentDownloads')
            .then(response => sendResponse(response))
            .catch(() => sendResponse({ downloads: [] }));
        return true;
    }

    // Open SwiftGrab app
    if (message.type === 'openApp') {
        bridgeFetch('/api/open')
            .then(response => sendResponse(response))
            .catch(error => sendResponse({ error: error.message }));
        return true;
    }

    // Open history
    if (message.type === 'openHistory') {
        bridgeFetch('/api/history')
            .then(response => sendResponse(response))
            .catch(error => sendResponse({ error: error.message }));
        return true;
    }

});

// Context menu for "Download with SwiftGrab"
chrome.runtime.onInstalled.addListener(() => {
    // Remove existing menus first
    chrome.contextMenus.removeAll(() => {
        chrome.contextMenus.create({
            id: 'swiftgrab-download-link',
            title: '⚡ Download with SwiftGrab',
            contexts: ['link']
        });

        chrome.contextMenus.create({
            id: 'swiftgrab-download-video',
            title: '⚡ Download Video with SwiftGrab',
            contexts: ['video']
        });

        chrome.contextMenus.create({
            id: 'swiftgrab-download-audio',
            title: '⚡ Download Audio with SwiftGrab',
            contexts: ['audio']
        });

        chrome.contextMenus.create({
            id: 'swiftgrab-download-image',
            title: '⚡ Download Image with SwiftGrab',
            contexts: ['image']
        });

        chrome.contextMenus.create({
            id: 'swiftgrab-download-page-video',
            title: '⚡ Capture Video from Page',
            contexts: ['page']
        });
    });
});

chrome.contextMenus.onClicked.addListener(async (info, tab) => {
    const video = ['swiftgrab-download-page-video', 'swiftgrab-download-video'].includes(info.menuItemId);
    const url = info.linkUrl || (/^https?:/i.test(info.srcUrl) ? info.srcUrl : info.pageUrl);
    try {
        await sendToSwiftGrab({type: video ? 'video' : 'download', url});
        chrome.action.setBadgeText({text: '✓'});
    } catch {
        chrome.action.setBadgeText({text: '!'});
    }
});

// Log when extension is loaded
console.log('SwiftGrab v4.0 loaded');
console.log('Bridge URL:', BRIDGE_URL);
console.log('Intercepting extensions:', INTERCEPT_EXTENSIONS.join(', '));

