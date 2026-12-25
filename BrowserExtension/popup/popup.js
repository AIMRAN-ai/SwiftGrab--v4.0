// SwiftGrab Browser Extension - Popup Script
// Handles UI interactions, settings, and communication with background script

const BRIDGE_URL = 'http://127.0.0.1:19615';

// Default settings
const DEFAULT_SETTINGS = {
    autoIntercept: true,
    minFileSize: 1,
    showVideoOverlay: true,
    defaultQuality: '1080p',
    showAudioOption: true,
    theme: 'dark'
};

// Current state
let settings = { ...DEFAULT_SETTINGS };
let detectedVideos = [];
let recentDownloads = [];

// DOM Elements
const elements = {
    // Main view
    mainView: null,
    settingsView: null,
    
    // Buttons
    settingsBtn: null,
    backBtn: null,
    addUrlBtn: null,
    downloadVideoBtn: null,
    openAppBtn: null,
    historyBtn: null,
    
    // Status
    statusIndicator: null,
    activeDownloads: null,
    completedDownloads: null,
    
    // Lists
    videosSection: null,
    videoList: null,
    downloadList: null,
    
    // Settings
    autoIntercept: null,
    minFileSize: null,
    showVideoOverlay: null,
    defaultQuality: null,
    showAudioOption: null,
    theme: null,
    
    // Modal
    qualityModal: null,
    closeModal: null,
    qualityOptions: null,
    videoTitle: null,
    videoThumb: null,
    videoDuration: null
};

// Initialize popup
document.addEventListener('DOMContentLoaded', async () => {
    initElements();
    await loadSettings();
    bindEvents();
    syncPopupIcon();
    await updateStatus();
    setInterval(updateStatus, 10000);
    await detectVideos();
    await loadRecentDownloads();
});

// Initialize DOM element references
function initElements() {
    elements.mainView = document.getElementById('mainView');
    elements.settingsView = document.getElementById('settingsView');
    elements.settingsBtn = document.getElementById('settingsBtn');
    elements.backBtn = document.getElementById('backBtn');
    elements.addUrlBtn = document.getElementById('addUrlBtn');
    elements.downloadVideoBtn = document.getElementById('downloadVideoBtn');
    elements.openAppBtn = document.getElementById('openAppBtn');
    elements.historyBtn = document.getElementById('historyBtn');
    elements.statusIndicator = document.getElementById('statusIndicator');
    elements.activeDownloads = document.getElementById('activeDownloads');
    elements.completedDownloads = document.getElementById('completedDownloads');
    elements.videosSection = document.getElementById('videosSection');
    elements.videoList = document.getElementById('videoList');
    elements.downloadList = document.getElementById('downloadList');
    elements.autoIntercept = document.getElementById('autoIntercept');
    elements.minFileSize = document.getElementById('minFileSize');
    elements.showVideoOverlay = document.getElementById('showVideoOverlay');
    elements.defaultQuality = document.getElementById('defaultQuality');
    elements.showAudioOption = document.getElementById('showAudioOption');
    elements.theme = document.getElementById('theme');
    elements.qualityModal = document.getElementById('qualityModal');
    elements.closeModal = document.getElementById('closeModal');
    elements.qualityOptions = document.getElementById('qualityOptions');
    elements.videoTitle = document.getElementById('videoTitle');
    elements.videoThumb = document.getElementById('videoThumb');
    elements.videoDuration = document.getElementById('videoDuration');
}

// Bind event handlers
function bindEvents() {
    // Navigation
    elements.settingsBtn.addEventListener('click', showSettings);
    elements.backBtn.addEventListener('click', hideSettings);
    
    // Actions
    elements.addUrlBtn.addEventListener('click', addUrl);
    elements.downloadVideoBtn.addEventListener('click', downloadCurrentVideo);
    elements.openAppBtn.addEventListener('click', openSwiftGrabApp);
    elements.historyBtn.addEventListener('click', openHistory);
    
    // Settings changes
    elements.autoIntercept.addEventListener('change', saveSettings);
    elements.minFileSize.addEventListener('change', saveSettings);
    elements.showVideoOverlay.addEventListener('change', handleVideoOverlayChange);
    elements.defaultQuality.addEventListener('change', saveSettings);
    elements.showAudioOption.addEventListener('change', saveSettings);
    elements.theme.addEventListener('change', handleThemeChange);
    
    // Modal
    elements.closeModal.addEventListener('click', closeQualityModal);
    document.querySelector('.modal-backdrop')?.addEventListener('click', closeQualityModal);
}

// Sync the popup logo icon with the app's current icon style
function syncPopupIcon() {
    chrome.storage.local.get('iconStyle', (result) => {
        const style = result.iconStyle || 'aqua';
        const logoIcon = document.getElementById('logoIcon');
        const aboutIcon = document.getElementById('aboutLogoIcon');

        if (logoIcon) {
            logoIcon.src = `../icons/icon_${style}_32.png`;
        }
        if (aboutIcon) {
            aboutIcon.src = `../icons/icon_${style}_48.png`;
        }
    });
}

// Load settings from storage
async function loadSettings() {
    try {
        const result = await chrome.storage.sync.get('settings');
        if (result.settings) {
            settings = { ...DEFAULT_SETTINGS, ...result.settings };
        }
        applySettingsToUI();
    } catch (e) {
        console.error('Failed to load settings:', e);
    }
}

// Apply settings to UI elements
function applySettingsToUI() {
    elements.autoIntercept.checked = settings.autoIntercept;
    elements.minFileSize.value = settings.minFileSize.toString();
    elements.showVideoOverlay.checked = settings.showVideoOverlay;
    elements.defaultQuality.value = settings.defaultQuality;
    elements.showAudioOption.checked = settings.showAudioOption;
    elements.theme.value = settings.theme;
    
    applyTheme(settings.theme);
}

// Save settings to storage
async function saveSettings() {
    settings = {
        autoIntercept: elements.autoIntercept.checked,
        minFileSize: parseInt(elements.minFileSize.value),
        showVideoOverlay: elements.showVideoOverlay.checked,
        defaultQuality: elements.defaultQuality.value,
        showAudioOption: elements.showAudioOption.checked,
        theme: elements.theme.value
    };
    
    try {
        await chrome.storage.sync.set({ settings });
        
        // Notify background script and content scripts
        chrome.runtime.sendMessage({ type: 'settingsChanged', settings });
        
        // Notify all tabs
        const tabs = await chrome.tabs.query({});
        tabs.forEach(tab => {
            chrome.tabs.sendMessage(tab.id, { type: 'settingsChanged', settings }).catch(() => {});
        });
    } catch (e) {
        console.error('Failed to save settings:', e);
    }
}

// Handle video overlay toggle
async function handleVideoOverlayChange() {
    await saveSettings();
    
    // Send message to content script to show/hide overlays
    try {
        const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
        if (tab) {
            chrome.tabs.sendMessage(tab.id, {
                type: 'toggleOverlay',
                show: elements.showVideoOverlay.checked
            }).catch(() => {});
        }
    } catch (e) {
        console.error('Failed to toggle overlay:', e);
    }
}

// Handle theme change
function handleThemeChange() {
    applyTheme(elements.theme.value);
    saveSettings();
}

// Apply theme
function applyTheme(theme) {
    // For now, only dark theme is fully implemented
    // Light theme would need CSS variables override
    document.body.setAttribute('data-theme', theme);
}

// Show settings view
function showSettings() {
    elements.settingsView.classList.remove('hidden');
}

// Hide settings view
function hideSettings() {
    elements.settingsView.classList.add('hidden');
}

// Update connection status via HTTP bridge
async function updateStatus() {
    try {
        const response = await bridgeFetch('/api/ping');

        if (response && response.status === 'ok') {
            setConnected(true);
            elements.activeDownloads.textContent = response.activeDownloads || '0';
            elements.completedDownloads.textContent = response.completedDownloads || '0';
        } else {
            setConnected(false);
        }
    } catch (e) {
        setConnected(false);
    }
}

// Set connection status UI
function setConnected(connected) {
    const dot = elements.statusIndicator.querySelector('.status-dot');
    const text = elements.statusIndicator.querySelector('span');
    
    if (connected) {
        dot.classList.add('active');
        dot.classList.remove('error');
        text.textContent = 'Connected';
    } else {
        dot.classList.remove('active');
        dot.classList.add('error');
        text.textContent = 'Disconnected';
    }
}

// Detect videos on current page
async function detectVideos() {
    try {
        const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
        if (!tab) return;
        
        // Ask content script for detected videos
        const response = await chrome.tabs.sendMessage(tab.id, { type: 'getVideos' }).catch(() => null);
        
        if (response && response.videos && response.videos.length > 0) {
            detectedVideos = response.videos;
            renderVideoList();
            elements.videosSection.style.display = 'block';
        } else {
            // Try to detect from background script
            const bgResponse = await chrome.runtime.sendMessage({ type: 'getPageVideos', tabId: tab.id });
            if (bgResponse && bgResponse.videos && bgResponse.videos.length > 0) {
                detectedVideos = bgResponse.videos;
                renderVideoList();
                elements.videosSection.style.display = 'block';
            }
        }
    } catch (e) {
        console.error('Failed to detect videos:', e);
    }
}

// Render video list
function renderVideoList() {
    elements.videoList.innerHTML = '';
    
    detectedVideos.forEach((video, index) => {
        const item = document.createElement('div');
        item.className = 'video-item fade-in';
        item.innerHTML = `
            <div class="video-item-thumb">▶</div>
            <div class="video-item-info">
                <div class="video-item-title">${escapeHtml(video.title || 'Video ' + (index + 1))}</div>
                <div class="video-item-meta">${video.duration || ''} ${video.quality || ''}</div>
            </div>
            <button class="video-item-btn" data-index="${index}">Download</button>
        `;
        
        item.querySelector('.video-item-btn').addEventListener('click', (e) => {
            e.stopPropagation();
            showQualityModal(video);
        });
        
        item.addEventListener('click', () => showQualityModal(video));
        
        elements.videoList.appendChild(item);
    });
}

// Show quality selection modal
function showQualityModal(video) {
    elements.videoTitle.textContent = video.title || 'Video';
    elements.videoDuration.textContent = video.duration || '';
    elements.videoThumb.textContent = '▶';
    
    // Generate quality options
    const qualities = video.formats || [
        { label: '1080p', quality: '1080p', format: 'mp4', size: '~150 MB' },
        { label: '720p', quality: '720p', format: 'mp4', size: '~80 MB' },
        { label: '480p', quality: '480p', format: 'mp4', size: '~40 MB' },
        { label: '360p', quality: '360p', format: 'mp4', size: '~20 MB' }
    ];
    
    elements.qualityOptions.innerHTML = '';
    
    qualities.forEach(q => {
        const option = document.createElement('div');
        option.className = 'quality-option';
        option.innerHTML = `
            <div class="quality-info">
                <span class="quality-label">${q.label}</span>
                <span class="quality-detail">${q.format.toUpperCase()} • ${q.size || 'Unknown size'}</span>
            </div>
            <span class="quality-badge hd">${q.quality}</span>
        `;
        option.addEventListener('click', () => downloadVideo(video, q));
        elements.qualityOptions.appendChild(option);
    });
    
    // Add audio-only option if enabled
    if (settings.showAudioOption) {
        const audioOption = document.createElement('div');
        audioOption.className = 'quality-option audio-only';
        audioOption.innerHTML = `
            <div class="quality-info">
                <span class="quality-label">🎵 Audio Only</span>
                <span class="quality-detail">MP3 • Best quality</span>
            </div>
            <span class="quality-badge audio">MP3</span>
        `;
        audioOption.addEventListener('click', () => downloadVideo(video, { quality: 'audio', format: 'mp3' }));
        elements.qualityOptions.appendChild(audioOption);
    }
    
    elements.qualityModal.classList.remove('hidden');
}

// Close quality modal
function closeQualityModal() {
    elements.qualityModal.classList.add('hidden');
}

// Download video with selected quality
async function downloadVideo(video, quality) {
    closeQualityModal();

    try {
        const response = await sendToApp('video', {
            url: [video.iframeSrc, video.src, video.url, video.pageUrl].find(value => /^https?:/i.test(value)),
            pageUrl: video.pageUrl,
            title: video.title,
            quality: quality.quality,
            format: quality.format,
            hlsUrl: video.hlsUrl || '',
            dashUrl: video.dashUrl || '',
            directUrl: video.directUrl || ''
        });

        if (response && response.status === 'ok') {
            showNotification('Download started!', 'success');
        } else {
            showNotification('Failed to start download', 'error');
        }
    } catch (e) {
        console.error('Download failed:', e);
        showNotification('SwiftGrab app not connected', 'error');
    }
}

// Load recent downloads
async function loadRecentDownloads() {
    try {
        const response = await bridgeFetch('/api/recentDownloads');

        if (response && response.downloads && response.downloads.length > 0) {
            recentDownloads = response.downloads;
            renderDownloadList();
        }
    } catch (e) {
        console.error('Failed to load recent downloads:', e);
    }
}

// Render download list
function renderDownloadList() {
    if (recentDownloads.length === 0) {
        elements.downloadList.innerHTML = `
            <div class="empty-state">
                <svg width="32" height="32" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5">
                    <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"></path>
                    <polyline points="7 10 12 15 17 10"></polyline>
                    <line x1="12" y1="15" x2="12" y2="3"></line>
                </svg>
                <p>No recent downloads</p>
            </div>
        `;
        return;
    }
    
    elements.downloadList.innerHTML = '';
    
    recentDownloads.forEach(download => {
        const icon = getFileIcon(download.fileName);
        const item = document.createElement('div');
        item.className = 'download-item fade-in';
        item.innerHTML = `
            <div class="download-item-icon">${icon}</div>
            <div class="download-item-info">
                <div class="download-item-name">${escapeHtml(download.fileName)}</div>
                <div class="download-item-size">${formatSize(download.size)}</div>
                ${download.progress < 100 ? `
                    <div class="download-item-progress">
                        <div class="download-item-progress-bar" style="width: ${download.progress}%"></div>
                    </div>
                ` : ''}
            </div>
            <div class="download-item-status">${download.status}</div>
        `;
        elements.downloadList.appendChild(item);
    });
}

// Add URL action
async function addUrl() {
    const url = prompt('Enter download URL:');
    if (!url) return;
    
    try {
        const response = await sendToApp('download', {
            url: url,
            autoStart: true
        });

        if (response && response.status === 'ok') {
            showNotification('Download added!', 'success');
            window.close();
        } else {
            showNotification('Failed to add download', 'error');
        }
    } catch (e) {
        console.error('Add URL failed:', e);
        showNotification('SwiftGrab app not connected', 'error');
    }
}

// Download current page video
async function downloadCurrentVideo() {
    if (detectedVideos.length > 0) {
        showQualityModal(detectedVideos[0]);
    } else {
        // Try to get video from current page
        try {
            const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
            if (tab) {
                const response = await sendToApp('video', {
                    pageUrl: tab.url,
                    title: tab.title
                });
                
                if (response && response.status === 'ok') {
                    showNotification('Analyzing page...', 'success');
                } else {
                    showNotification('No video found on this page', 'error');
                }
            }
        } catch (e) {
            showNotification('Failed to detect video', 'error');
        }
    }
}

// Open SwiftGrab app
async function openSwiftGrabApp() {
    try {
        await bridgeFetch('/api/open');
    } catch (e) {
        showNotification('SwiftGrab app not running', 'error');
    }
}

// Open history in app
async function openHistory() {
    try {
        await bridgeFetch('/api/history');
    } catch (e) {
        showNotification('SwiftGrab app not connected', 'error');
    }
}

// HTTP bridge communication
async function bridgeFetch(endpoint, body = null) {
    const options = {
        method: 'POST', redirect: 'error', credentials: 'omit', signal: AbortSignal.timeout(6000),
        body: JSON.stringify(body || {}),
        headers: { 'Content-Type': 'application/json' }
    };
    const response = await fetch(`${BRIDGE_URL}${endpoint}`, options);
    return response.json();
}

// Send a message to SwiftGrab app via HTTP bridge
async function sendToApp(type, body) {
    return bridgeFetch(`/api/${type}`, body);
}

// Show notification toast
function showNotification(message, type = 'info') {
    // Simple console log for now - could be enhanced with toast UI
    console.log(`[SwiftGrab] ${type}: ${message}`);
}

// Utility: Escape HTML
function escapeHtml(text) {
    const div = document.createElement('div');
    div.textContent = text;
    return div.innerHTML;
}

// Utility: Format file size
function formatSize(bytes) {
    if (!bytes) return 'Unknown';
    const units = ['B', 'KB', 'MB', 'GB'];
    let size = bytes;
    let unitIndex = 0;
    while (size >= 1024 && unitIndex < units.length - 1) {
        size /= 1024;
        unitIndex++;
    }
    return `${size.toFixed(1)} ${units[unitIndex]}`;
}

// Utility: Get file icon
function getFileIcon(fileName) {
    if (!fileName) return '📄';
    const ext = fileName.split('.').pop()?.toLowerCase();
    const icons = {
        mp4: '🎬', mkv: '🎬', avi: '🎬', mov: '🎬', webm: '🎬',
        mp3: '🎵', flac: '🎵', wav: '🎵', aac: '🎵', ogg: '🎵',
        zip: '📦', rar: '📦', '7z': '📦', tar: '📦',
        pdf: '📄', doc: '📄', docx: '📄',
        exe: '⚙️', msi: '⚙️', dmg: '⚙️',
        iso: '💿', img: '💿'
    };
    return icons[ext] || '📄';
}
