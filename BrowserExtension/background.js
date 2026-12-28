// SwiftGrab Browser Extension - Download & Video Interceptor
// Works with Chrome, Edge, and other Chromium browsers
// Supports: Direct downloads, YouTube, HLS/M3U8, DASH/MPD
const BRIDGE_URL = "http://127.0.0.1:19615";
// Small helper that SwiftGrab registers with the browser. It can start the app when it is closed.
const NATIVE_HOST = "com.swiftgrab.downloader";

// Extension settings (loaded from storage)
let extensionSettings = {
    autoIntercept: true,
    minFileSize: 0 // MB — 0 means intercept all files by default
};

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

// Pages whose address identifies the video. For these the page address beats any media address,
// because it gives SwiftGrab every quality and the sound track.
const VIDEO_PATTERNS = [
    /youtube(?:-nocookie)?\.com\/(watch|embed|live|shorts|playlist|clip)/i,
    /youtu\.be\//i,
    /vimeo\.com\/(?:video\/|channels\/[^/]+\/|showcase\/\d+\/video\/)?\d+/i,
    /dailymotion\.com\/(?:embed\/)?video|dai\.ly\//i,
    /facebook\.com\/(?:.*\/videos|watch|reel|plugins\/video|share\/[vr]\/)|fb\.watch\//i,
    /(?:^|[/.])(?:twitter|x)\.com\/.*\/status\//i,
    /instagram\.com\/(?:[^/]+\/)?(?:p|reels?|tv)\//i,
    /tiktok\.com\/(?:@.*\/video|t\/|embed)/i,
    /twitch\.tv\/(?:videos|[^/]+\/clip)|clips\.twitch\.tv\//i,
    /reddit\.com\/r\/[^/]+\/comments/i,
    /bilibili\.com\/(?:video|bangumi)|b23\.tv\//i,
    /streamable\.com\/\w+/i,
    /rumble\.com\/(?:v|embed)/i,
    /bitchute\.com\/(?:video|embed)/i,
    /soundcloud\.com\/[^/]+\/[^/]+/i
];

// Streams that pages requested, by tab. The browser stops this script when it is idle,
// so they are also kept in session storage.
const capturedStreams = new Map();
const streamsReady = Promise.resolve(chrome.storage.session?.get('streams')).then(saved => {
    for (const [tab, streams] of Object.entries(saved?.streams ?? {}))
        if (!capturedStreams.has(Number(tab))) capturedStreams.set(Number(tab), streams);
}).catch(() => {});

function saveStreams() {
    chrome.storage.session?.set({ streams: Object.fromEntries(capturedStreams) }).catch(() => {});
}

// ── Initialization ──────────────────────────────────────────────

// Load settings from storage on startup
const settingsReady = chrome.storage.sync.get('settings').then(({settings}) => {
    Object.assign(extensionSettings, settings);
});

// Keep the badge and icon in step with the app while this script is awake.
async function checkConnection() {
    let interval = 60000;
    try {
        const data = await bridgeFetch('/api/ping');
        if (data?.status === 'ok') {
            interval = data.recommendedPollInterval || 15000;
            if (data.iconStyle && data.iconStyle !== currentIconStyle) applyExtensionIcon(data.iconStyle);
            chrome.action.setBadgeText({ text: '' });
        }
    } catch { /* Closed. The next download starts it. */ }
    setTimeout(checkConnection, interval);
}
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

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

async function isRunning() {
    try { return (await bridgeFetch('/api/ping')).status === 'ok'; } catch { return false; }
}

async function waitUntilRunning(seconds) {
    for (let i = 0; i < seconds * 2; i++) {
        if (await isRunning()) return true;
        await delay(500);
    }
    return false;
}

let starting = null;

/** Starts SwiftGrab through its helper when it is closed. Simultaneous requests share one start. */
function ensureRunning() {
    return starting ??= (async () => {
        if (await isRunning()) return true;
        try {
            const reply = await chrome.runtime.sendNativeMessage(NATIVE_HOST, { action: 'launch' });
            if (reply?.status !== 'ok') return false;
        } catch { return false; } // The helper is not registered.
        return waitUntilRunning(30);
    })().finally(() => { starting = null; });
}

/**
 * Hands one download to SwiftGrab.
 * clickedTab is set only when a person asked for this download. Then a swiftgrab:// link, for which
 * the browser may ask permission, is the second way to start the app.
 */
async function sendToSwiftGrab(message, clickedTab) {
    const url = message.url || message.pageUrl;
    const video = message.type === 'video' || isVideoPage(url) || isStreamingManifest(url);
    const job = {
        url, quality: message.quality, mime: message.mime, mediaUrl: message.mediaUrl,
        referrer: message.referrer !== url ? message.referrer : undefined,
        title: message.title, userAgent: message.userAgent
    };
    if (await ensureRunning()) {
        const reply = await bridgeFetch(video ? '/api/video' : '/api/download', job);
        if (reply.status !== 'ok') throw new Error(reply.message || 'Download not accepted');
        return reply;
    }
    if (clickedTab === undefined) throw new Error('SwiftGrab is not running');

    const fields = Object.entries({ ...job, kind: video ? 'video' : undefined }).filter(([, value]) => value);
    // The link carries the whole request, so it must not be posted again afterwards.
    await chrome.tabs.update(clickedTab, { url: 'swiftgrab://download?' + new URLSearchParams(fields) });
    if (!await waitUntilRunning(20)) throw new Error('SwiftGrab did not open. Install it, or open it once, then try again.');
    return { status: 'ok' };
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
    return /\.(?:m3u8|mpd|ism)(?:[/?#]|$)/i.test(url) || /\/manifest(?:[/?#(]|$)/i.test(url);
}

/** Chooses the address that gives SwiftGrab the most to work with, and a second one to fall back to. */
async function sendVideoRequest(info, tabId) {
    await streamsReady;
    const web = value => /^https?:/i.test(value || '') ? value : undefined;
    const page = web(info.pageUrl) || web(info.url);
    const streams = capturedStreams.get(tabId) || [];
    // Players load the list of all qualities first. Later requests are for a single quality.
    const captured = (streams.find(stream => /master/i.test(stream.url)) || streams[0])?.url;
    const media = web(info.src) || captured;

    let url;
    if (page && isVideoPage(page)) url = page;
    else if (web(info.iframeSrc)) url = info.iframeSrc;
    // With several videos on an unknown page, the page address could give a different one.
    else if (web(info.src) && !info.onlyVideo) url = info.src;
    else url = page || media;
    if (!url) throw new Error('No downloadable video found');

    return sendToSwiftGrab({
        type: 'video', url, quality: info.quality, title: info.title,
        mediaUrl: media !== url && !isVideoPage(url) ? media : undefined, referrer: page
    }, tabId);
}

/**
 * True when the file can be fetched without the browser's cookies. SwiftGrab never receives cookies,
 * so files behind a login must stay with the browser.
 */
async function isPublicFile(url) {
    const stop = new AbortController();
    const timer = setTimeout(() => stop.abort(), 8000);
    try {
        const response = await fetch(url, { method: 'GET', credentials: 'omit', cache: 'no-store', signal: stop.signal });
        return response.ok && !/^(?:text\/html|application\/xhtml)/i.test(response.headers.get('content-type') || '');
    } catch { return false; } finally {
        clearTimeout(timer);
        stop.abort(); // Only the headers matter.
    }
}

// ── DOWNLOAD INTERCEPTION: onCreated — intercepts actual file downloads after MIME is known ──
chrome.downloads.onCreated.addListener(async (downloadItem) => {
    await settingsReady;
    const url = downloadItem.finalUrl || downloadItem.url;
    const fileSize = downloadItem.totalBytes || downloadItem.fileSize || 0;
    const mime = downloadItem.mime || '';

    if (downloadItem.byExtensionId || (downloadItem.state && downloadItem.state !== 'in_progress') ||
        !shouldIntercept(url, fileSize, mime)) return;

    // The browser waits while SwiftGrab starts, and carries on if SwiftGrab cannot take the file.
    try { await chrome.downloads.pause(downloadItem.id); }
    catch { return; } // Already finished.
    try {
        if (!await isPublicFile(url)) throw new Error('This file needs the browser');
        await sendToSwiftGrab({ url, mime, referrer: downloadItem.referrer || undefined,
            userAgent: globalThis.navigator?.userAgent });
    } catch (error) {
        console.log('SwiftGrab: Left to the browser:', error.message);
        await chrome.downloads.resume(downloadItem.id).catch(() => {});
        return;
    }
    await chrome.downloads.cancel(downloadItem.id).catch(() => {});
    await chrome.downloads.erase({ id: downloadItem.id }).catch(() => {});
});

// Listen for web requests to capture streaming manifests
chrome.webRequest.onBeforeRequest.addListener(
    (details) => {
        if (details.tabId >= 0 && isStreamingManifest(details.url)) {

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
            saveStreams();
        }
    },
    { urls: ["<all_urls>"] },
    []
);

// Clean up captured streams when tab is closed
chrome.tabs.onUpdated.addListener((id, change) => {
    if (change.url && capturedStreams.delete(id)) saveStreams();
});
chrome.tabs.onRemoved.addListener((tabId) => {
    if (capturedStreams.delete(tabId)) saveStreams();
});

// Handle messages from content scripts or popup
chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
    // Get video streams for current tab
    if (message.action === 'getVideoStreams' || message.type === 'getVideoStreams') {
        const tabId = sender.tab?.id || message.tabId;
        streamsReady.then(() => sendResponse({ streams: capturedStreams.get(tabId) || [] }));
        return true;
    }

    // Get page videos for popup
    if (message.type === 'getPageVideos') {
        streamsReady.then(() => sendResponse({
            videos: (capturedStreams.get(message.tabId) || []).map((stream, index) => ({
                title: `Stream ${index + 1}`, src: stream.url, type: stream.type
            }))
        }));
        return true;
    }

    // Download video with quality
    if (message.action === 'downloadVideo') {
        sendVideoRequest(message.videoInfo, sender.tab?.id ?? message.tabId)
            .then(response => sendResponse({ success: true, response }))
            .catch(error => sendResponse({ success: false, error: error.message }));
        return true;
    }

    // A clicked magnet link, or an address typed into the popup
    if (message.action === 'downloadUrl') {
        sendToSwiftGrab({ url: message.url, title: message.title, referrer: message.referrer },
            sender.tab?.id ?? message.tabId)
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
        ensureRunning().then(() => bridgeFetch('/api/open'))
            .then(response => sendResponse(response))
            .catch(error => sendResponse({ error: error.message }));
        return true;
    }

    // Open history
    if (message.type === 'openHistory') {
        ensureRunning().then(() => bridgeFetch('/api/history'))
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
    const menu = info.menuItemId;
    try {
        await settingsReady;
        const quality = extensionSettings.defaultQuality;
        if (menu === 'swiftgrab-download-video' || menu === 'swiftgrab-download-page-video')
            await sendVideoRequest({ src: info.srcUrl, pageUrl: info.frameUrl || info.pageUrl, title: tab?.title, quality }, tab?.id);
        else
            await sendToSwiftGrab({ url: info.linkUrl || info.srcUrl || info.pageUrl, referrer: info.pageUrl, quality }, tab?.id);
        chrome.action.setBadgeText({text: '✓'});
    } catch {
        chrome.action.setBadgeText({text: '!'});
    }
});
