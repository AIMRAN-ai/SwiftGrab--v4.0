// SwiftGrab Browser Extension - Content Script
// Detects videos and injects download overlay buttons

(function() {
    'use strict';

    // Configuration
    const OVERLAY_CLASS = 'swiftgrab-overlay';
    const BUTTON_CLASS = 'swiftgrab-download-btn';
    const PANEL_CLASS = 'swiftgrab-panel';

    // State
    let settings = {
        autoIntercept: true,
        showVideoOverlay: true,
        defaultQuality: '1080p',
        showAudioOption: true
    };
    let detectedVideos = [];
    let observerInitialized = false;

    // Initialize when DOM is ready
    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }

    function init() {
        document.addEventListener('click', captureMagnet, true);
        // The page that holds a known player already shows a button for it.
        if (window !== window.top && isVideoIframe({ src: location.href })) return;
        loadSettings();
        setupMessageListener();
        detectAndInjectOverlays();
        setupMutationObserver();

    }

    // Browsers hand magnet links to another program instead of downloading them.
    async function captureMagnet(event) {
        const link = event.target.closest?.('a[href^="magnet:"]');
        if (!link || !settings.autoIntercept || !event.isTrusted || event.button !== 0) return;
        event.preventDefault();
        showToast('Opening SwiftGrab...');
        const reply = await chrome.runtime.sendMessage({ action: 'downloadUrl', url: link.href }).catch(() => null);
        if (reply?.success) showToast('Torrent added to SwiftGrab');
        else {
            showToast(reply?.error || 'SwiftGrab is not available', 'error');
            location.href = link.href;
        }
    }

    // Load settings from storage
    async function loadSettings() {
        try {
            const result = await chrome.storage.sync.get('settings');
            if (result.settings) {
                settings = { ...settings, ...result.settings };
            }
            if (settings.showVideoOverlay) {
                detectAndInjectOverlays();
            }
        } catch (e) {
            console.error('SwiftGrab: Failed to load settings:', e);
        }
    }

    // Setup message listener for popup communication
    function setupMessageListener() {
        chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
            switch (message.type) {
                case 'getVideos':
                    sendResponse({ videos: detectedVideos.filter(v => !v.element || v.element.isConnected)
                        .map(snapshotVideo) });
                    break;
                case 'settingsChanged':
                    settings = { ...settings, ...message.settings };
                    if (settings.showVideoOverlay) {
                        removeAllOverlays(); // The buttons name the chosen quality.
                        detectAndInjectOverlays();
                    } else {
                        removeAllOverlays();
                    }
                    break;
                case 'toggleOverlay':
                    if (message.show) {
                        detectAndInjectOverlays();
                    } else {
                        removeAllOverlays();
                    }
                    break;
            }
            return true;
        });
    }

    // Detect videos and inject overlays
    function detectAndInjectOverlays() {
        if (!settings.showVideoOverlay) return;

        // Find all video elements
        const videos = document.querySelectorAll('video');
        videos.forEach(video => {
            if (!video.hasAttribute('data-swiftgrab-processed')) {
                processVideoElement(video);
            }
        });

        // Find video iframes (YouTube, Vimeo, etc.)
        const iframes = document.querySelectorAll('iframe');
        iframes.forEach(iframe => {
            if (isVideoIframe(iframe) && !iframe.hasAttribute('data-swiftgrab-processed')) {
                processVideoIframe(iframe);
            }
        });

    }

    // A single-page player can reuse the same element for a different URL.
    function snapshotVideo({element, ...video}) {
        return {
            ...video, pageUrl: location.href, url: location.href, title: document.title,
            onlyVideo: document.querySelectorAll('video').length === 1,
            src: element?.currentSrc || element?.src || video.src
        };
    }

    // Process a video element
    function processVideoElement(video, container = null) {
        // Mark as processed
        video.setAttribute('data-swiftgrab-processed', 'true');
        
        // Get video info
        const videoInfo = extractVideoInfo(video);
        if (videoInfo) {
            detectedVideos.push(videoInfo);
        }

        // Find the best container for the overlay
        const parent = container || findBestContainer(video);
        if (!parent) return;

        // Make container relative if needed
        const parentStyle = window.getComputedStyle(parent);
        if (parentStyle.position === 'static') {
            parent.style.position = 'relative';
        }

        // Create and inject overlay button
        injectOverlayButton(parent, videoInfo || { element: video });
    }

    // Process video iframe
    function processVideoIframe(iframe) {
        iframe.setAttribute('data-swiftgrab-processed', 'true');
        
        const src = iframe.src || '';
        const videoInfo = {
            type: 'iframe',
            url: window.location.href,
            pageUrl: window.location.href,
            title: document.title,
            iframeSrc: src,
            platform: detectPlatform(src)
        };
        
        detectedVideos.push(videoInfo);

        // Find container
        const parent = findBestContainer(iframe);
        if (!parent) return;

        const parentStyle = window.getComputedStyle(parent);
        if (parentStyle.position === 'static') {
            parent.style.position = 'relative';
        }

        injectOverlayButton(parent, videoInfo);
    }

    // Check if iframe is a video iframe
    function isVideoIframe(iframe) {
        const src = iframe.src || '';
        const videoPatterns = [
            /youtube(?:-nocookie)?\.com\/embed/i,
            /player\.vimeo\.com/i,
            /dailymotion\.com\/embed/i,
            /facebook\.com\/plugins\/video/i,
            /twitch\.tv\/embed/i,
            /streamable\.com\/[a-z0-9]+/i,
            /bitchute\.com\/embed/i
        ];
        return videoPatterns.some(pattern => pattern.test(src));
    }

    // Detect video platform
    function detectPlatform(url) {
        if (/youtube/i.test(url)) return 'youtube';
        if (/vimeo/i.test(url)) return 'vimeo';
        if (/dailymotion/i.test(url)) return 'dailymotion';
        if (/facebook/i.test(url)) return 'facebook';
        if (/twitch/i.test(url)) return 'twitch';
        return 'unknown';
    }

    // Extract video information
    function extractVideoInfo(video) {
        const info = {
            type: 'video',
            url: window.location.href,
            pageUrl: window.location.href,
            title: document.title,
            src: video.src || video.currentSrc,
            duration: formatDuration(video.duration),
            width: video.videoWidth,
            height: video.videoHeight,
            quality: getQualityLabel(video.videoHeight),
            element: video
        };

        // Try to get source elements
        const sources = video.querySelectorAll('source');
        if (sources.length > 0) {
            info.sources = Array.from(sources).map(s => ({
                src: s.src,
                type: s.type
            }));
        }

        return info;
    }

    // Find the best container for overlay
    function findBestContainer(element) {
        let current = element.parentElement;
        let best = current;
        let iterations = 0;

        while (current && iterations < 5) {
            const style = window.getComputedStyle(current);
            const rect = current.getBoundingClientRect();
            
            // Look for a container with reasonable size
            if (rect.width >= 200 && rect.height >= 150) {
                best = current;
                break;
            }
            
            current = current.parentElement;
            iterations++;
        }

        return best || element.parentElement;
    }

    // Inject overlay button with context-aware label
    function injectOverlayButton(container, videoInfo) {
        // Check if already has overlay
        if (container.querySelector(`.${BUTTON_CLASS}`)) return;

        // Create button with video-specific label
        const quality = settings.defaultQuality;
        const button = document.createElement('div');
        button.className = BUTTON_CLASS;
        button.innerHTML = `
            <svg class="swiftgrab-icon" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
                <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/>
                <polyline points="7 10 12 15 17 10"/>
                <line x1="12" y1="15" x2="12" y2="3"/>
            </svg>
            <span class="swiftgrab-text">⚡ Download ${escapeHtml(quality === 'best' ? 'best quality' : quality)}</span>
            <span class="swiftgrab-more" title="Choose quality">▾</span>
        `;

        // Add click handler
        button.addEventListener('click', (e) => {
            e.preventDefault();
            e.stopPropagation();
            if (!e.isTrusted) return;
            if (e.target.closest('.swiftgrab-more')) showDownloadPanel(button, snapshotVideo(videoInfo));
            else downloadWithQuality(snapshotVideo(videoInfo), quality, 'mp4', 'video');
        });

        container.appendChild(button);
    }

    // Show download panel with quality options
    function showDownloadPanel(button, videoInfo) {
        // Remove existing panels
        document.querySelectorAll(`.${PANEL_CLASS}`).forEach(p => p.remove());

        // Create panel
        const panel = document.createElement('div');
        panel.className = PANEL_CLASS;
        
        // Generate quality options
        const qualities = generateQualityOptions(videoInfo);
        
        panel.innerHTML = `
            <div class="swiftgrab-panel-header">
                <span class="swiftgrab-panel-title">⚡ SwiftGrab</span>
                <button class="swiftgrab-panel-close">×</button>
            </div>
            <div class="swiftgrab-panel-content">
                <div class="swiftgrab-video-title">${escapeHtml(videoInfo.title || 'Video')}</div>
                <div class="swiftgrab-quality-list">
                    ${qualities.map(q => `
                        <button class="swiftgrab-quality-btn ${q.type === 'audio' ? 'audio' : ''}" 
                                data-quality="${q.quality}" 
                                data-format="${q.format}"
                                data-type="${q.type || 'video'}">
                            <span class="quality-label">${q.label}</span>
                            <span class="quality-format">${q.format.toUpperCase()}</span>
                        </button>
                    `).join('')}
                </div>
            </div>
        `;

        // Position panel
        const buttonRect = button.getBoundingClientRect();
        panel.style.top = `${buttonRect.bottom + 5}px`;
        panel.style.right = `${window.innerWidth - buttonRect.right}px`;

        // Add event handlers
        panel.querySelector('.swiftgrab-panel-close').addEventListener('click', (e) => {
            e.stopPropagation();
            panel.remove();
        });

        panel.querySelectorAll('.swiftgrab-quality-btn').forEach(btn => {
            btn.addEventListener('click', (e) => {
                if (!e.isTrusted) return;
                e.stopPropagation();
                const quality = btn.dataset.quality;
                const format = btn.dataset.format;
                const type = btn.dataset.type;
                downloadWithQuality(videoInfo, quality, format, type);
                panel.remove();
            });
        });

        // Close on outside click
        document.addEventListener('click', function closePanel(e) {
            if (!panel.contains(e.target) && !button.contains(e.target)) {
                panel.remove();
                document.removeEventListener('click', closePanel);
            }
        });

        document.body.appendChild(panel);
        // Keep the whole list visible for videos near the bottom of the window.
        const top = Math.min(buttonRect.bottom + 5, window.innerHeight - panel.offsetHeight - 5);
        panel.style.top = `${Math.max(5, top)}px`;
    }

    // Generate quality options — includes 4K and 8K for high-resolution video support
    function generateQualityOptions(videoInfo) {
        const options = [];

        // Video qualities — from highest to lowest, including 4K and 8K
        const qualities = ['best', '8K', '4K', '2K', '1080p', '720p', '480p', '360p', '240p', '144p'];
        qualities.forEach(q => {
            options.push({
                label: q === 'best' ? 'Best available' : q,
                quality: q,
                format: 'mp4',
                type: 'video'
            });
        });

        // Audio option
        if (settings.showAudioOption) {
            for (const format of ['mp3', 'm4a'])
                options.push({ label: '🎵 Audio only', quality: format, format, type: 'audio' });
        }

        return options;
    }

    // Download with selected quality
    async function downloadWithQuality(videoInfo, quality, format, type) {
        try {
            showToast('Opening SwiftGrab...', 'success', 60000);
            // Send to background script
            const reply = await chrome.runtime.sendMessage({
                action: 'downloadVideo',
                videoInfo: {
                    url: videoInfo.url || videoInfo.pageUrl,
                    pageUrl: videoInfo.pageUrl || window.location.href,
                    title: videoInfo.title || document.title,
                    src: videoInfo.src,
                    quality: quality,
                    format: format,
                    type: type,
                    onlyVideo: videoInfo.onlyVideo,
                    iframeSrc: videoInfo.iframeSrc,
                    platform: videoInfo.platform
                }
            });

            if (!reply?.success) throw new Error(reply?.error || 'SwiftGrab unavailable');
            showToast(`Starting ${quality} download...`);
        } catch (e) {
            console.error('SwiftGrab: Download failed:', e);
            showToast(e.message || 'Failed to start download', 'error', 6000);
        }
    }

    // Show toast notification
    function showToast(message, type = 'success', duration = 3000) {
        // Remove existing toasts
        document.querySelectorAll('.swiftgrab-toast').forEach(t => t.remove());

        const toast = document.createElement('div');
        toast.className = `swiftgrab-toast ${type}`;
        toast.innerHTML = `
            <span class="toast-icon">${type === 'success' ? '⚡' : '⚠️'}</span>
            <span class="toast-message">${escapeHtml(message)}</span>
        `;

        document.body.appendChild(toast);

        // Animate in
        requestAnimationFrame(() => {
            toast.classList.add('show');
        });

        // Remove after delay
        setTimeout(() => {
            toast.classList.remove('show');
            setTimeout(() => toast.remove(), 300);
        }, duration);
    }

    // Remove all overlays
    function removeAllOverlays() {
        document.querySelectorAll(`.${BUTTON_CLASS}`).forEach(el => el.remove());
        document.querySelectorAll(`.${PANEL_CLASS}`).forEach(el => el.remove());
        document.querySelectorAll('[data-swiftgrab-processed]').forEach(el => {
            el.removeAttribute('data-swiftgrab-processed');
        });
        detectedVideos = [];
    }

    // Setup mutation observer for dynamic content
    function setupMutationObserver() {
        if (observerInitialized) return;
        observerInitialized = true;

        const observer = new MutationObserver((mutations) => {
            let shouldRescan = false;

            for (const mutation of mutations) {
                if (mutation.addedNodes.length > 0) {
                    for (const node of mutation.addedNodes) {
                        if (node.nodeType === Node.ELEMENT_NODE) {
                            if (node.tagName === 'VIDEO' || 
                                node.tagName === 'IFRAME' ||
                                node.querySelector?.('video') ||
                                node.querySelector?.('iframe')) {
                                shouldRescan = true;
                                break;
                            }
                        }
                    }
                }
                if (shouldRescan) break;
            }

            if (shouldRescan && settings.showVideoOverlay) {
                // Debounce rescans
                clearTimeout(window.swiftgrabRescanTimeout);
                window.swiftgrabRescanTimeout = setTimeout(() => {
                    detectAndInjectOverlays();
                }, 500);
            }
        });

        observer.observe(document.body, {
            childList: true,
            subtree: true
        });
    }

    // Utility: Format duration
    function formatDuration(seconds) {
        if (!seconds || isNaN(seconds)) return '';
        const mins = Math.floor(seconds / 60);
        const secs = Math.floor(seconds % 60);
        return `${mins}:${secs.toString().padStart(2, '0')}`;
    }

    // Utility: Get quality label from height
    function getQualityLabel(height) {
        if (!height) return '';
        if (height >= 2160) return '4K';
        if (height >= 1440) return '2K';
        if (height >= 1080) return '1080p';
        if (height >= 720) return '720p';
        if (height >= 480) return '480p';
        return '360p';
    }

    // Utility: Escape HTML
    function escapeHtml(text) {
        const div = document.createElement('div');
        div.textContent = text || '';
        return div.innerHTML;
    }

})();
